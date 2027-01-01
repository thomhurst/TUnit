using System.Collections.Concurrent;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Microsoft.CodeAnalysis;

namespace TUnit.ImpactAnalysis;

/// <summary>
/// Reads whether a library can find types of the application that nothing hands to it, such as handlers in an assembly. Every such
/// search goes through a few members of .NET, which the metadata of the library lists when its code uses them.
/// </summary>
internal static class LibrarySearch
{
    // Whether the code of an assembly names such a member, by its module version ID: a build can replace the file at a path.
    private static readonly ConcurrentDictionary<Guid, bool> Known = new();

    /// <summary>The methods that make MVC and Razor find controllers, pages and components in the assemblies of the application.</summary>
    internal static bool FindsMvcTypes(string method) =>
        method is "AddControllers" or "AddControllersWithViews" or "AddMvc" or "AddMvcCore" or "AddRazorPages" or "MapRazorComponents";

    /// <summary>
    /// Whether the assembly, or a library that it references, can search assemblies for types. True when that is unknown, such as
    /// for a reference assembly, which has no code, or a library that the compilation does not reference.
    /// </summary>
    internal static bool CanFindTypes(Compilation compilation, IAssemblySymbol library)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { library.Identity.Name };
        var pending = new Stack<IAssemblySymbol>([library]);
        while (pending.TryPop(out var assembly))
        {
            if (compilation.GetMetadataReference(assembly) is not PortableExecutableReference { FilePath: { } path } || IsInReferenceFolder(path) ||
                assembly.GetMetadata()?.GetModules() is not [var module, ..] || Known.GetOrAdd(module.GetModuleVersionId(), static (_, code) => Read(code), module))
            {
                return true;
            }

            foreach (var reference in assembly.Modules.SelectMany(part => part.ReferencedAssemblySymbols))
            {
                if (!InFramework(reference.Identity) && seen.Add(reference.Identity.Name))
                {
                    pending.Push(reference);
                }
            }
        }

        return false;
    }

    // Calls into these count by the member that the library names, as they do in the code of the application.
    // Other authors also name libraries System.Something or Microsoft.Something, which the key of the assembly tells apart.
    internal static bool InFramework(AssemblyIdentity assembly) => assembly.Name is "System" or "mscorlib" or "netstandard" ||
        (assembly.Name.StartsWith("Microsoft.", StringComparison.Ordinal) || assembly.Name.StartsWith("System.", StringComparison.Ordinal)) &&
        Convert.ToHexString(assembly.PublicKeyToken.AsSpan()) is
            "B77A5C561934E089" or "B03F5F7F11D50A3A" or "7CEC85D7BEA7798E" or "CC7B13FFCD2DDD51" or "31BF3856AD364E35" or "ADB9793829DDAE60";

    // Packages keep reference assemblies in this folder. Not all of them have the attribute.
    private static bool IsInReferenceFolder(string path) =>
        Path.GetDirectoryName(path)?.Split('/', '\\').Contains("ref", StringComparer.OrdinalIgnoreCase) == true;

    private static bool Read(ModuleMetadata module)
    {
        try
        {
            var reader = module.GetMetadataReader();
            var assemblyTypes = reader.TypeReferences.Where(handle => Name(reader, handle) is "System.Reflection.Assembly" or "System.Reflection.Module")
                .Select(handle => CodedIndex.TypeDefOrRefOrSpec(handle)).ToHashSet();
            return IsReferenceAssembly(reader) || NamesSearch(reader) || reader.MemberReferences.Any(handle => Finds(reader, reader.GetMemberReference(handle), assemblyTypes));
        }
        catch (Exception error) when (error is IOException or BadImageFormatException or InvalidOperationException)
        {
            return true;
        }
    }

    // Reflection and dynamic calls find a member by a text in the code, such as typeof(Assembly).GetMethod("GetTypes").
    private static bool NamesSearch(MetadataReader reader)
    {
        for (var text = MetadataTokens.UserStringHandle(1); !text.IsNil && MetadataTokens.GetHeapOffset(text) < reader.GetHeapSize(HeapIndex.UserString); text = reader.GetNextHandle(text))
        {
            if (reader.GetUserString(text) is "GetTypes" or "GetExportedTypes" or "GetForwardedTypes" or "DefinedTypes" or "ExportedTypes" or
                "get_DefinedTypes" or "get_ExportedTypes" or "FindTypes" or "EntryPoint" or "get_EntryPoint" or
                // These find one type by its name. The text does not tell which overload it means.
                "GetType" or "GetTypeFromProgID" or "GetTypeFromCLSID" or "GetTypeFromAssembly" or "CreateInstance" or "CreateInstanceFrom" or "ResolveType")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsReferenceAssembly(MetadataReader reader) => reader.IsAssembly && reader.GetAssemblyDefinition().GetCustomAttributes().Any(handle =>
        reader.GetCustomAttribute(handle).Constructor is { Kind: HandleKind.MemberReference } constructor &&
        reader.GetMemberReference((MemberReferenceHandle)constructor).Parent is { Kind: HandleKind.TypeReference } type &&
        Name(reader, (TypeReferenceHandle)type) == "System.Runtime.CompilerServices.ReferenceAssemblyAttribute");

    private static bool Finds(MetadataReader reader, MemberReference member, HashSet<int> assemblyTypes)
    {
        if (member.Parent.Kind != HandleKind.TypeReference)
        {
            return false;
        }

        var owner = Name(reader, (TypeReferenceHandle)member.Parent);
        var name = reader.GetString(member.Name);
        return owner switch
        {
            "System.Reflection.Assembly" => name is "GetType" or "GetTypes" or "GetExportedTypes" or "GetForwardedTypes" or "CreateInstance" or
                "get_DefinedTypes" or "get_ExportedTypes" or "get_EntryPoint",
            // The same as extension methods.
            "System.Reflection.AssemblyExtensions" => name is "GetTypes" or "GetExportedTypes",
            "System.Reflection.Module" => name is "GetType" or "GetTypes" or "FindTypes" || name.StartsWith("Resolve", StringComparison.Ordinal),
            // The static ones look a type up by its name.
            "System.Type" => name is "GetType" or "GetTypeFromProgID" or "GetTypeFromCLSID" && !reader.GetBlobReader(member.Signature).ReadSignatureHeader().IsInstance,
            "System.Activator" => name == "CreateInstanceFrom" || name == "CreateInstance" && reader.GetBlobBytes(member.Signature).Contains((byte)SignatureTypeCode.String),
            "System.AppDomain" => name.StartsWith("CreateInstance", StringComparison.Ordinal),
            "Microsoft.Extensions.DependencyModel.DependencyContext" => true,
            // MEF finds the parts of an assembly, by its path, or of the assemblies in a folder.
            "System.ComponentModel.Composition.Hosting.AssemblyCatalog" or "System.ComponentModel.Composition.Hosting.DirectoryCatalog" or "System.ComponentModel.Composition.Hosting.ApplicationCatalog" => true,
            "System.Runtime.Serialization.FormatterServices" => name == "GetTypeFromAssembly",
            _ when owner.StartsWith("System.", StringComparison.Ordinal) && !owner.StartsWith("System.Composition.", StringComparison.Ordinal) &&
                !owner.StartsWith("System.ComponentModel.Composition.", StringComparison.Ordinal) => false,
            // Hands an assembly to another library, such as AddApplicationPart, or makes MVC search.
            _ => FindsMvcTypes(name) || name.Contains("Assembl", StringComparison.Ordinal) || Takes(reader.GetBlobReader(member.Signature), assemblyTypes)
        };
    }

    // Whether the signature has one of the types. Tries every position, so other bytes can also look like one, which only keeps tests.
    private static bool Takes(BlobReader signature, HashSet<int> types)
    {
        for (var offset = 0; offset < signature.Length - 1; offset++)
        {
            signature.Offset = offset;
            if (signature.ReadByte() == (byte)SignatureTypeKind.Class && signature.TryReadCompressedInteger(out var type) && types.Contains(type))
            {
                return true;
            }
        }

        return false;
    }

    private static string Name(MetadataReader reader, TypeReferenceHandle handle)
    {
        var type = reader.GetTypeReference(handle);
        var space = reader.GetString(type.Namespace);
        return space.Length == 0 ? reader.GetString(type.Name) : space + "." + reader.GetString(type.Name);
    }
}

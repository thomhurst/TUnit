using System.Collections.Concurrent;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;

namespace TUnit.ImpactAnalysis;

/// <summary>
/// Reads the constructor of a type in a referenced assembly. A constructor of a library can call a virtual member that a type of the
/// repository overrides, which then runs when the object is created. A constructor that only calls the constructor of its base cannot.
/// </summary>
internal static class LibraryConstructors
{
    private static readonly ConcurrentDictionary<(string Path, string Type), bool> Known = new();

    /// <summary>
    /// Whether the parameterless constructor of the type only calls the parameterless constructor of its base. False when the
    /// assembly has no file or no code for it, such as a reference assembly.
    /// </summary>
    internal static bool CallsOnlyBase(Compilation compilation, INamedTypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_Object)
        {
            return true;
        }

        if (compilation.GetMetadataReference(type.ContainingAssembly) is not PortableExecutableReference { FilePath: { } path } || !File.Exists(path))
        {
            return false;
        }

        var name = MetadataName(type.OriginalDefinition);
        return Known.GetOrAdd((path, name), key => Read(key.Path, key.Type));
    }

    private static string MetadataName(INamedTypeSymbol type) => type.ContainingType is { } outer
        ? MetadataName(outer) + "+" + type.MetadataName
        : type.ContainingNamespace is { IsGlobalNamespace: false } space ? space.ToDisplayString() + "." + type.MetadataName : type.MetadataName;

    private static bool Read(string path, string name)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var image = new PEReader(stream);
            if (!image.HasMetadata)
            {
                return false;
            }

            var reader = image.GetMetadataReader();
            foreach (var handle in reader.TypeDefinitions)
            {
                var definition = reader.GetTypeDefinition(handle);
                if (FullName(reader, definition) != name)
                {
                    continue;
                }

                foreach (var methodHandle in definition.GetMethods())
                {
                    var method = reader.GetMethodDefinition(methodHandle);
                    if (reader.GetString(method.Name) == ".ctor" && ParameterCount(reader, method) == 0)
                    {
                        return method.RelativeVirtualAddress != 0 && OnlyCallsBase(reader, image.GetMethodBody(method.RelativeVirtualAddress).GetILBytes());
                    }
                }

                return false;
            }

            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string FullName(MetadataReader reader, TypeDefinition definition)
    {
        var name = reader.GetString(definition.Name);
        var outer = definition.GetDeclaringType();
        if (!outer.IsNil)
        {
            return FullName(reader, reader.GetTypeDefinition(outer)) + "+" + name;
        }

        var space = reader.GetString(definition.Namespace);
        return space.Length == 0 ? name : space + "." + name;
    }

    private static int ParameterCount(MetadataReader reader, MethodDefinition method)
    {
        var signature = reader.GetBlobReader(method.Signature);
        signature.ReadSignatureHeader();
        return signature.ReadCompressedInteger();
    }

    // Only nop, ldarg.0, a call of a constructor and ret: the shape that a constructor without code or field initializers compiles to.
    private static bool OnlyCallsBase(MetadataReader reader, byte[]? code)
    {
        if (code == null)
        {
            return false;
        }

        for (var offset = 0; offset < code.Length;)
        {
            switch (code[offset])
            {
                case 0x00: // nop
                case 0x02: // ldarg.0
                case 0x2A: // ret
                    offset++;
                    break;
                case 0x28 when offset + 5 <= code.Length: // call
                    var token = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(offset + 1));
                    var called = MetadataTokens.EntityHandle(token);
                    var calledName = called.Kind switch
                    {
                        HandleKind.MethodDefinition => reader.GetString(reader.GetMethodDefinition((MethodDefinitionHandle)called).Name),
                        HandleKind.MemberReference => reader.GetString(reader.GetMemberReference((MemberReferenceHandle)called).Name),
                        _ => null
                    };
                    if (calledName != ".ctor")
                    {
                        return false;
                    }

                    offset += 5;
                    break;
                default:
                    return false;
            }
        }

        return true;
    }
}

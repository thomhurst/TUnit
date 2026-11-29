using TUnit.SourceGeneration;
using System.Globalization;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Core.SourceGenerator.CodeGenerators.Helpers;
using TUnit.Core.SourceGenerator.Extensions;
using TUnit.Core.SourceGenerator.Helpers;
using TUnit.Core.SourceGenerator.Models;
using TUnit.Core.SourceGenerator.Models.Extracted;
using TUnit.Core.SourceGenerator.Utilities;

namespace TUnit.Core.SourceGenerator.Generators;

/// <summary>
/// Refactored HookMetadataGenerator that uses primitive-only models for proper incremental caching.
/// All symbol access happens in the transform step; only primitives are stored in the model.
/// </summary>
[Generator]
public class HookMetadataGenerator : IIncrementalGenerator
{
    public const string ExtractBeforeHooks = "ExtractBeforeHooks";
    public const string ExtractAfterHooks = "ExtractAfterHooks";
    public const string ExtractBeforeEveryHooks = "ExtractBeforeEveryHooks";
    public const string ExtractAfterEveryHooks = "ExtractAfterEveryHooks";
    public const string HookFileOrder = "HookFileOrder";
    public const string HookClassGroups = "HookClassGroups";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var enabledProvider = GenerationEnabled.CreateProvider(context);

        var beforeHooks = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                "TUnit.Core.BeforeAttribute",
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, _) => ExtractHookModel(ctx, "Before"))
            .Where(static m => m is not null)
            .WithTrackingName(ExtractBeforeHooks);

        var afterHooks = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                "TUnit.Core.AfterAttribute",
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, _) => ExtractHookModel(ctx, "After"))
            .Where(static m => m is not null)
            .WithTrackingName(ExtractAfterHooks);

        var beforeEveryHooks = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                "TUnit.Core.BeforeEveryAttribute",
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, _) => ExtractHookModel(ctx, "BeforeEvery"))
            .Where(static m => m is not null)
            .WithTrackingName(ExtractBeforeEveryHooks);

        var afterEveryHooks = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                "TUnit.Core.AfterEveryAttribute",
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, _) => ExtractHookModel(ctx, "AfterEvery"))
            .Where(static m => m is not null)
            .WithTrackingName(ExtractAfterEveryHooks);

        // Combined in pairs and flattened to arrays straight away. A single chain of three Combines
        // carries ((a, b), c) and (((a, b), c), d) tuples of ImmutableArray, and the runtime JIT-compiles
        // a separate copy of Roslyn's generic node code for each of those value-type shapes.
        var allHooks = CombineCollected(beforeHooks, afterHooks)
            .Combine(CombineCollected(beforeEveryHooks, afterEveryHooks))
            .Select(static (data, _) => new[] { data.Left[0], data.Left[1], data.Right[0], data.Right[1] });

        // The files that declare hooks, in compilation order. Only this small list is compared between
        // runs, so edits that add, remove or reorder unrelated files leave the grouping step cached.
        var hookFileOrder = allHooks
            .Select(static (hookArrays, _) => GetHookFilePaths(hookArrays))
            .Combine(context.CompilationProvider)
            .Select(static (data, _) => OrderByCompilation(data.Left, data.Right))
            .WithTrackingName(HookFileOrder);

        // Group hooks by declaring class so each class gets one generated file instead of one per hook.
        // .Collect() is a fan-in, so grouping re-runs when any hook model changes, but it only arranges
        // already-extracted models. HookClassGroup's value equality means only the changed class's file
        // is re-emitted.
        var hookClassGroups = allHooks
            .Combine(hookFileOrder)
            .Combine(enabledProvider)
            .SelectMany(static (data, _) =>
            {
                var ((hookArrays, fileOrder), isEnabled) = data;
                return isEnabled
                    ? GroupHooksByClass(hookArrays, fileOrder)
                    : [];
            })
            .WithTrackingName(HookClassGroups);

        context.RegisterSourceOutput(hookClassGroups, GenerateHookClassFile);
    }

    private static IncrementalValueProvider<ImmutableArray<HookModel?>[]> CombineCollected(
        IncrementalValuesProvider<HookModel?> first,
        IncrementalValuesProvider<HookModel?> second)
    {
        return first.Collect()
            .Combine(second.Collect())
            .Select(static (data, _) => new[] { data.Left, data.Right });
    }

    private static EquatableArray<string> GetHookFilePaths(ImmutableArray<HookModel?>[] hookArrays)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hooks in hookArrays)
        {
            foreach (var hook in hooks)
            {
                if (hook is not null)
                {
                    paths.Add(hook.FilePath);
                }
            }
        }

        // Sorted so equal sets compare equal and the compilation-order step stays cached.
        var sorted = paths.ToArray();
        Array.Sort(sorted, StringComparer.Ordinal);
        return new EquatableArray<string>(sorted);
    }

    /// <summary>
    /// Orders the files that declare hooks as their syntax trees are ordered in the compilation. The compiler
    /// emits types in that order, which is the order reflection discovery sees them in.
    /// </summary>
    private static EquatableArray<string> OrderByCompilation(EquatableArray<string> hookFilePaths, Compilation compilation)
    {
        if (hookFilePaths.Length == 0)
        {
            return hookFilePaths;
        }

        var remaining = new HashSet<string>(hookFilePaths, StringComparer.Ordinal);
        var ordered = new List<string>(remaining.Count);
        foreach (var tree in compilation.SyntaxTrees)
        {
            // Removing also lists a path shared by several trees (e.g. empty paths in tests) only once.
            if (remaining.Remove(tree.FilePath))
            {
                ordered.Add(tree.FilePath);

                if (remaining.Count == 0)
                {
                    break;
                }
            }
        }

        // Defensive: a hook whose path matches no tree still gets a deterministic rank.
        foreach (var path in hookFilePaths)
        {
            if (remaining.Contains(path))
            {
                ordered.Add(path);
            }
        }

        return new EquatableArray<string>(ordered.ToArray());
    }

    private static IEnumerable<HookClassGroup> GroupHooksByClass(ImmutableArray<HookModel?>[] hookArrays, EquatableArray<string> fileOrder)
    {
        var fileRanks = new Dictionary<string, int>(fileOrder.Length, StringComparer.Ordinal);
        for (var i = 0; i < fileOrder.Length; i++)
        {
            fileRanks[fileOrder[i]] = i;
        }

        // A type's fully qualified name identifies it within a compilation, so grouping by it matches
        // grouping by symbol while keeping the pipeline free of symbols.
        //
        // Registration indices come from runtime counters incremented by static field initializers, which
        // run in generated-file order. Groups are therefore emitted in the source order of each class's
        // first hook: file in compilation order, then line, then column. Hooks of one kind in different
        // classes then register in declaration order, as they did with per-hook files and as reflection
        // discovery does. Grouping by first appearance in the concatenated per-kind arrays would instead
        // move a class ahead just because it has a Before hook.
        return hookArrays
            .SelectMany(static hooks => hooks)
            .Where(static hook => hook is not null)
            .GroupBy(static hook => hook!.FullyQualifiedTypeName, StringComparer.Ordinal)
            .Select(group =>
            {
                var first = group
                    .OrderBy(hook => fileRanks[hook!.FilePath])
                    .ThenBy(static hook => hook!.LineNumber)
                    .ThenBy(static hook => hook!.ColumnNumber)
                    .First()!;
                return (FileRank: fileRanks[first.FilePath], first.LineNumber, first.ColumnNumber, Group: group);
            })
            .OrderBy(static entry => entry.FileRank)
            .ThenBy(static entry => entry.LineNumber)
            .ThenBy(static entry => entry.ColumnNumber)
            .ThenBy(static entry => entry.Group.Key, StringComparer.Ordinal)
            .Select(static entry => new HookClassGroup
            {
                FullyQualifiedTypeName = entry.Group.Key,
                Hooks = entry.Group.Select(static hook => hook!).ToEquatableArray()
            });
    }

    private static void GenerateHookClassFile(SourceProductionContext context, HookClassGroup group)
    {
        // Tracks the hook being generated so a failure names it.
        var hook = group.Hooks[0];
        try
        {
            using var writer = new CodeWriter();
            WriteHookClassFileHeader(writer);

            foreach (var current in group.Hooks)
            {
                hook = current;
                GenerateHookMembers(writer, hook);
            }

            WriteHookClassFileFooter(writer);

            context.AddSource($"{GetUniqueName(group.FullyQualifiedTypeName, group.FullyQualifiedTypeName)}.Hooks.g.cs", writer.ToString());
        }
        catch (Exception ex)
        {
            var descriptor = new DiagnosticDescriptor(
                GeneratorDiagnosticIds.HookMetadataGenerationFailed,
                "Hook metadata generation failed",
                "Failed to generate hook metadata for {0} (at {1}:{2}): {3}",
                "TUnit",
                DiagnosticSeverity.Error,
                isEnabledByDefault: true);

            var hookName = $"{hook.MinimalTypeName}.{hook.MethodName}";
            context.ReportDiagnostic(Diagnostic.Create(descriptor, Location.None, hookName, hook.FilePath, hook.LineNumber, ex.Message));
        }
    }

    /// <summary>
    /// Extracts all needed data as primitives in the transform step.
    /// This enables proper incremental caching.
    /// </summary>
    private static HookModel? ExtractHookModel(GeneratorAttributeSyntaxContext context, string hookKind)
    {
        if (context.TargetSymbol is not IMethodSymbol methodSymbol)
        {
            return null;
        }

        var typeSymbol = methodSymbol.ContainingType;
        if (typeSymbol is null)
        {
            return null;
        }

        if (methodSymbol.DeclaredAccessibility != Accessibility.Public)
        {
            return null;
        }

        var hookAttribute = context.Attributes[0];
        var hookType = GetHookType(hookAttribute);

        if (!IsValidHookMethod(methodSymbol, hookType, hookKind))
        {
            return null;
        }

        var location = context.TargetNode.GetLocation();
        var filePath = location.SourceTree?.FilePath ?? hookAttribute.ConstructorArguments.ElementAtOrDefault(1).Value.ToInvariantString() ?? "";
        var startPosition = location.GetLineSpan().StartLinePosition;
        var lineNumber = startPosition.Line + 1;

        var order = GetHookOrder(hookAttribute);
        var hookExecutor = GetHookExecutorType(methodSymbol);

        // Determine parameter patterns
        var paramCount = methodSymbol.Parameters.Length;
        var hasCancellationTokenOnly = false;
        var hasContextOnly = false;
        var hasContextAndCancellationToken = false;
        string? firstParameterTypeName = null;

        if (paramCount >= 1)
        {
            var firstParam = methodSymbol.Parameters[0];
            var firstParamType = firstParam.Type;
            firstParameterTypeName = firstParamType.Name;

            if (firstParamType.Name == "CancellationToken" && firstParamType.ContainingNamespace?.ToString() == "System.Threading")
            {
                hasCancellationTokenOnly = paramCount == 1;
            }
            else
            {
                hasContextOnly = paramCount == 1;
            }

            if (paramCount == 2)
            {
                hasContextAndCancellationToken = true;
            }
        }

        // Check for open generic type
        var isOpenGeneric = typeSymbol.IsGenericType && typeSymbol.TypeArguments.Any(t => t.TypeKind == TypeKind.TypeParameter);

        // Pre-generate method info expression
        var methodInfoExpression = GenerateMethodInfoExpression(typeSymbol, methodSymbol);

        // Extract parameters using the existing static method
        var parameters = ParameterModel.ExtractAll(methodSymbol);

        // Extract type parameters
        var typeParams = typeSymbol.TypeParameters.Select(t => t.Name).ToArray();

        return new HookModel
        {
            FullyQualifiedTypeName = typeSymbol.GloballyQualified(),
            MinimalTypeName = typeSymbol.Name,
            Namespace = typeSymbol.ContainingNamespace?.ToDisplayString() ?? string.Empty,
            AssemblyName = typeSymbol.ContainingAssembly.Name,
            MethodName = methodSymbol.Name,
            FilePath = filePath,
            LineNumber = lineNumber,
            ColumnNumber = startPosition.Character,
            HookKind = hookKind,
            HookType = hookType,
            Order = order,
            HookExecutorTypeName = hookExecutor,
            IsStatic = methodSymbol.IsStatic,
            IsAsync = methodSymbol.IsAsync,
            ReturnsVoid = methodSymbol.ReturnsVoid,
            ReturnType = methodSymbol.ReturnType.GloballyQualified(),
            ParameterCount = paramCount,
            HasCancellationTokenOnly = hasCancellationTokenOnly,
            HasContextOnly = hasContextOnly,
            HasContextAndCancellationToken = hasContextAndCancellationToken,
            FirstParameterTypeName = firstParameterTypeName,
            Parameters = new EquatableArray<ParameterModel>(parameters),
            ClassIsGenericType = typeSymbol.IsGenericType,
            ClassIsOpenGeneric = isOpenGeneric,
            ClassTypeParameters = new EquatableArray<string>(typeParams),
            MethodInfoExpression = methodInfoExpression,
            HookAttribute = ExtractedAttribute.Extract(hookAttribute),
            MethodAttributes = new EquatableArray<ExtractedAttribute>(
                methodSymbol.GetAttributes().Select(a => ExtractedAttribute.Extract(a)).ToArray())
        };
    }

    private static string GenerateMethodInfoExpression(INamedTypeSymbol typeSymbol, IMethodSymbol methodSymbol)
    {
        // Generate the MethodMetadata expression as a string - no header since this is inline
        using var writer = new CodeWriter(includeHeader: false);
        MetadataGenerationHelper.WriteMethodMetadata(writer, methodSymbol, typeSymbol);
        return writer.ToString();
    }

    /// <summary>
    /// Appends multi-line text inline, where the first line continues on the current line
    /// and subsequent lines are indented with the writer's current indentation level.
    /// </summary>
    private static void AppendInlineMultilineText(ICodeWriter writer, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var lines = text.Split(["\r\n", "\r", "\n"], StringSplitOptions.None);

        // Skip trailing empty lines
        var endIndex = lines.Length - 1;
        while (endIndex >= 0 && string.IsNullOrWhiteSpace(lines[endIndex]))
        {
            endIndex--;
        }

        for (var i = 0; i <= endIndex; i++)
        {
            if (i == 0)
            {
                // First line: append directly (continues on current line), preserve trailing whitespace
                writer.Append(lines[i]);
            }
            else
            {
                // Subsequent lines: use AppendLine then Append to get proper indentation
                // Preserve trailing whitespace as it may be intentional
                writer.AppendLine();
                writer.Append(lines[i]);
            }
        }
    }

    private static bool IsValidHookMethod(IMethodSymbol method, string hookType, string hookKind)
    {
        var returnType = method.ReturnType;
        if (returnType.SpecialType != SpecialType.System_Void &&
            returnType.Name != "Task" &&
            returnType.Name != "ValueTask")
        {
            return false;
        }

        if (method.Parameters.Length > 2)
        {
            return false;
        }

        if (method.Parameters.Length >= 1)
        {
            var firstParam = method.Parameters[0];
            var firstParamType = firstParam.Type;
            var firstParamTypeName = firstParamType.Name;
            var firstParamNamespace = firstParamType.ContainingNamespace?.ToString();

            if (firstParamTypeName == "CancellationToken" && firstParamNamespace == "System.Threading")
            {
                return method.Parameters.Length == 1;
            }

            var isBefore = hookKind is "Before" or "BeforeEvery";
            var expectedContextType = hookType switch
            {
                "Test" => "TestContext",
                "Class" => "ClassHookContext",
                "Assembly" => "AssemblyHookContext",
                "TestSession" => "TestSessionContext",
                "TestDiscovery" => isBefore ? "BeforeTestDiscoveryContext" : "TestDiscoveryContext",
                _ => null
            };

            if (expectedContextType == null || firstParamNamespace != "TUnit.Core" || firstParamTypeName != expectedContextType)
            {
                return false;
            }

            if (method.Parameters.Length == 2)
            {
                var secondParam = method.Parameters[1];
                var secondParamType = secondParam.Type;
                return secondParamType.Name == "CancellationToken" &&
                       secondParamType.ContainingNamespace?.ToString() == "System.Threading";
            }
        }

        return true;
    }

    private static string GetHookType(AttributeData attribute)
    {
        if (attribute.ConstructorArguments.Length > 0 &&
            attribute.ConstructorArguments[0].Value is int hookTypeValue)
        {
            return hookTypeValue switch
            {
                0 => "Test",
                1 => "Class",
                2 => "Assembly",
                3 => "TestSession",
                4 => "TestDiscovery",
                _ => "Test"
            };
        }
        return "Test";
    }

    private static int GetHookOrder(AttributeData attribute)
    {
        var orderArg = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Order");
        if (orderArg.Value.Value is int order)
        {
            return order;
        }
        return 0;
    }

    private static string? GetHookExecutorType(IMethodSymbol methodSymbol)
    {
        var hookExecutorAttribute = methodSymbol.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.Name == "HookExecutorAttribute" ||
                                 a.AttributeClass is { IsGenericType: true, ConstructedFrom.Name: "HookExecutorAttribute" });

        if (hookExecutorAttribute == null)
        {
            return null;
        }

        if (hookExecutorAttribute.AttributeClass?.IsGenericType == true)
        {
            var typeArg = hookExecutorAttribute.AttributeClass.TypeArguments.FirstOrDefault();
            return typeArg?.GloballyQualified();
        }

        var typeArgument = hookExecutorAttribute.ConstructorArguments.FirstOrDefault();
        if (typeArgument.Value is ITypeSymbol typeSymbol)
        {
            return typeSymbol.GloballyQualified();
        }

        return null;
    }

    private static void WriteHookClassFileHeader(CodeWriter writer)
    {
        writer.AppendLine("#nullable enable");
        writer.AppendLine("#pragma warning disable CS9113 // Parameter is unread.");
        writer.AppendLine();
        writer.AppendLine("using System;");
        writer.AppendLine("using System.Reflection;");
        writer.AppendLine("using System.Threading;");
        writer.AppendLine("using System.Threading.Tasks;");
        writer.AppendLine("using global::TUnit.Core;");
        writer.AppendLine("using global::TUnit.Core.Hooks;");
        writer.AppendLine();
        writer.AppendLine("namespace TUnit.Generated");
        writer.AppendLine("{");
        writer.Indent();
        writer.AppendLine("internal static partial class TUnit_HookRegistration");
        writer.AppendLine("{");
        writer.Indent();
    }

    private static void WriteHookClassFileFooter(CodeWriter writer)
    {
        writer.Unindent();
        writer.AppendLine("}");
        writer.Unindent();
        writer.AppendLine("}");
    }

    /// <summary>
    /// Emits one hook's registration field and body method as members of the shared
    /// TUnit_HookRegistration partial class. The registration is a single field initializer, so the
    /// .cctor contains no per-hook method calls: all hook registrations compile into ONE JIT'd method.
    /// </summary>
    private static void GenerateHookMembers(CodeWriter writer, HookModel hook)
    {
        var safeName = GetSafeFileName(hook);

        writer.Append($"static readonly int _h_{safeName} = ");
        GenerateInlineHookRegistration(writer, hook, $"{safeName}_Body");
        writer.AppendLine(";");
        writer.AppendLine();

        GenerateHookDelegate(writer, hook, $"{safeName}_Body");
    }

    private static string GetSafeFileName(HookModel hook)
    {
        // Readable name from full type name, method name, simple parameter type names and hook kind/type.
        var baseName = $"{hook.FullyQualifiedTypeName}_{hook.MethodName}";

        if (hook.Parameters.Length > 0)
        {
            var paramTypes = string.Join('_', hook.Parameters.Select(p => SanitizeForFileName(GetSimpleTypeName(p.TypeName))));
            baseName += $"__{paramTypes}";
        }

        baseName += $"_{hook.HookKind}_{hook.HookType}";

        // Sanitizing is not injective (A_B.C and A.B_C both become A_B_C, and parameter types are
        // shortened), so a stable hash of the exact hook identity keeps member names unique within the
        // shared TUnit_HookRegistration partial class.
        var identity = $"{hook.FullyQualifiedTypeName}.{hook.MethodName}({string.Join(",", hook.Parameters.Select(static p => p.TypeName))})|{hook.HookKind}|{hook.HookType}";

        return GetUniqueName(baseName, identity);
    }

    /// <summary>
    /// Returns a readable, sanitized name with a stable hash of <paramref name="identity"/> appended,
    /// so distinct identities that sanitize to the same text still get distinct names.
    /// </summary>
    private static string GetUniqueName(string readableName, string identity)
    {
        return $"{SanitizeForFileName(readableName)}_{FileNameHelper.GetStableHashCode(identity):x8}";
    }

    private static string SanitizeForFileName(string input)
    {
        return input
            .Replace("global::", "")
            .Replace("@", "_")
            .Replace(".", "_")
            .Replace("<", "_")
            .Replace(">", "_")
            .Replace(",", "_")
            .Replace(" ", "")
            .Replace("`", "_")
            .Replace("::", "_");
    }

    /// <summary>
    /// Extracts the simple type name from a fully qualified type name.
    /// e.g., "global::System.Threading.CancellationToken" -> "CancellationToken"
    /// </summary>
    private static string GetSimpleTypeName(string fullyQualifiedTypeName)
    {
        // Remove global:: prefix
        var typeName = fullyQualifiedTypeName.StartsWith("global::", StringComparison.Ordinal)
            ? fullyQualifiedTypeName.Substring(8)
            : fullyQualifiedTypeName;

        // Get the last segment (simple type name)
        var lastDot = typeName.LastIndexOf('.');
        return lastDot >= 0 ? typeName.Substring(lastDot + 1) : typeName;
    }

    /// <summary>
    /// Emits a single SourceRegistrar.RegisterHook(...) expression for use as a field initializer.
    /// Module init pays only for one HookRegistrationIndices.GetNext*() increment + a static
    /// lambda reference; the heavy MethodMetadata/ClassMetadata graph is constructed lazily
    /// on first hook execution via LazyHookEntry.Materialize().
    /// </summary>
    private static void GenerateInlineHookRegistration(CodeWriter writer, HookModel hook, string bodyName)
    {
        var typeDisplay = hook.FullyQualifiedTypeName;
        var isInstance = hook.HookKind is "Before" or "After" && hook.HookType == "Test";

        // Determine collection name and key expression
        var (collectionName, keyExpr) = GetHookCollectionAndKey(hook, typeDisplay, isInstance);
        var indexExpr = $"global::TUnit.Core.HookRegistrationIndices.GetNext{GetHookIndexMethodName(hook)}";

        if (keyExpr != null)
        {
            writer.AppendLine($"global::TUnit.Core.SourceRegistrar.RegisterHook(global::TUnit.Core.Sources.{collectionName}, {keyExpr}, {indexExpr},");
        }
        else
        {
            writer.AppendLine($"global::TUnit.Core.SourceRegistrar.RegisterHook(global::TUnit.Core.Sources.{collectionName}, {indexExpr},");
        }

        writer.Indent();
        writer.AppendLine("static __registrationIndex =>");
        GenerateHookObject(writer, hook, isInstance, bodyName);
        writer.Unindent();
        writer.Append(")");
    }

    private static (string collectionName, string? keyExpr) GetHookCollectionAndKey(HookModel hook, string typeDisplay, bool isInstance)
    {
        return (hook.HookType, hook.HookKind, isInstance) switch
        {
            ("Test", "Before", true) => ("BeforeTestHooks", $"typeof({typeDisplay})"),
            ("Test", "After", true) => ("AfterTestHooks", $"typeof({typeDisplay})"),
            ("Test", "Before", false) => ("BeforeEveryTestHooks", null),
            ("Test", "After", false) => ("AfterEveryTestHooks", null),
            ("Test", "BeforeEvery", _) => ("BeforeEveryTestHooks", null),
            ("Test", "AfterEvery", _) => ("AfterEveryTestHooks", null),
            ("Class", "Before", _) => ("BeforeClassHooks", $"typeof({typeDisplay})"),
            ("Class", "After", _) => ("AfterClassHooks", $"typeof({typeDisplay})"),
            ("Class", "BeforeEvery", _) => ("BeforeEveryClassHooks", null),
            ("Class", "AfterEvery", _) => ("AfterEveryClassHooks", null),
            ("Assembly", "Before", _) => ("BeforeAssemblyHooks", $"typeof({typeDisplay}).Assembly"),
            ("Assembly", "After", _) => ("AfterAssemblyHooks", $"typeof({typeDisplay}).Assembly"),
            ("Assembly", "BeforeEvery", _) => ("BeforeEveryAssemblyHooks", null),
            ("Assembly", "AfterEvery", _) => ("AfterEveryAssemblyHooks", null),
            ("TestSession", "Before" or "BeforeEvery", _) => ("BeforeTestSessionHooks", null),
            ("TestSession", "After" or "AfterEvery", _) => ("AfterTestSessionHooks", null),
            ("TestDiscovery", "Before" or "BeforeEvery", _) => ("BeforeTestDiscoveryHooks", null),
            ("TestDiscovery", "After" or "AfterEvery", _) => ("AfterTestDiscoveryHooks", null),
            _ => throw new ArgumentException($"Unknown hook: {hook.HookType}/{hook.HookKind}")
        };
    }

    private static void GenerateHookDelegate(CodeWriter writer, HookModel hook, string bodyName)
    {
        var contextType = GetContextTypeForBody(hook.HookType, hook.HookKind);
        var isInstanceHook = hook.HookKind is "Before" or "After" && hook.HookType == "Test";
        var parameters = isInstanceHook
            ? $"object instance, {contextType} context, CancellationToken cancellationToken"
            : $"{contextType} context, CancellationToken cancellationToken";

        if (hook.ClassIsOpenGeneric && (isInstanceHook || hook.IsStatic))
        {
            // Open generic hooks resolve the method through reflection at run time.
            using (writer.BeginBlock($"private static async ValueTask {bodyName}({parameters})"))
            {
                if (isInstanceHook)
                {
                    GenerateReflectionBasedInvocation(writer, hook);
                }
                else
                {
                    GenerateOpenGenericStaticInvocation(writer, hook);
                }
            }

            writer.AppendLine();
            return;
        }

        var className = hook.FullyQualifiedTypeName;
        var methodCall = (isInstanceHook && !hook.IsStatic ? "typedInstance" : className) + "." + hook.MethodName + GetArgumentList(hook);
        var returnShape = GetReturnShape(hook);

        if (returnShape == HookReturnShape.Other)
        {
            // Unrecognised awaitable: keep the general-purpose conversion.
            using (writer.BeginBlock($"private static async ValueTask {bodyName}({parameters})"))
            {
                if (isInstanceHook)
                {
                    writer.AppendLine($"var typedInstance = ({className})instance;");
                }

                writer.AppendLine($"await AsyncConvert.Convert(() => {methodCall});");
            }

            writer.AppendLine();
            return;
        }

        // Direct call with no async state machine or lambda. The hook classes in TUnit.Core invoke
        // Body through HookBodyInvoker, an async wrapper that gives these bodies async-method
        // semantics: synchronous exceptions become a faulted (or, for OperationCanceledException,
        // canceled) task, and ExecutionContext changes made by the hook do not leak to the caller.
        using (writer.BeginBlock($"private static ValueTask {bodyName}({parameters})"))
        {
            if (isInstanceHook)
            {
                writer.AppendLine($"var typedInstance = ({className})instance;");
            }

            switch (returnShape)
            {
                case HookReturnShape.Void:
                    writer.AppendLine($"{methodCall};");
                    writer.AppendLine("return default;");
                    break;
                case HookReturnShape.Task:
                    writer.AppendLine($"return new ValueTask({methodCall});");
                    break;
                case HookReturnShape.ValueTask:
                    writer.AppendLine($"return {methodCall};");
                    break;
            }
        }

        writer.AppendLine();
    }

    private enum HookReturnShape
    {
        Void,
        Task,
        ValueTask,
        Other
    }

    private static HookReturnShape GetReturnShape(HookModel hook)
    {
        if (hook.ReturnsVoid)
        {
            return HookReturnShape.Void;
        }

        return hook.ReturnType switch
        {
            "global::System.Threading.Tasks.Task" => HookReturnShape.Task,
            "global::System.Threading.Tasks.ValueTask" => HookReturnShape.ValueTask,
            _ when hook.ReturnType.StartsWith("global::System.Threading.Tasks.Task<", StringComparison.Ordinal) => HookReturnShape.Task,
            _ => HookReturnShape.Other
        };
    }

    private static string GetArgumentList(HookModel hook)
    {
        if (hook.HasCancellationTokenOnly)
        {
            return "(cancellationToken)";
        }

        if (hook.HasContextOnly)
        {
            return "(context)";
        }

        if (hook.HasContextAndCancellationToken)
        {
            return "(context, cancellationToken)";
        }

        return "()";
    }

    private static void GenerateReflectionBasedInvocation(CodeWriter writer, HookModel hook)
    {
        // The hook's class is open generic here, so its closed type is only known from the instance. Look the
        // method up on the generic definition named by typeof, which trimming and Native AOT can see and preserve
        // (a lookup on instance.GetType() cannot be analysed: IL2075, #7430), then bind it to the instance's closed
        // type through its handle. Searching the definition also finds a private hook declared on a base class.
        // The parameter types pick the hook out from any overloads of the same name.
        var openType = $"typeof({hook.FullyQualifiedTypeName})";
        var parameterTypes = hook.Parameters.Length == 0
            ? "global::System.Type.EmptyTypes"
            : $"new global::System.Type[] {{ {string.Join(", ", hook.Parameters.Select(p => $"typeof({p.TypeName})"))} }}";
        writer.AppendLine($"var openMethod = {openType}.GetMethod(\"{hook.MethodName}\", global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.DeclaredOnly | {(hook.IsStatic ? "global::System.Reflection.BindingFlags.Static" : "global::System.Reflection.BindingFlags.Instance")}, null, {parameterTypes}, null)!;");
        writer.AppendLine("global::System.Type? closedType = instance.GetType();");
        writer.AppendLine($"while (closedType != null && !(closedType.IsGenericType && closedType.GetGenericTypeDefinition() == {openType}))");
        writer.AppendLine("{");
        writer.Indent();
        writer.AppendLine("closedType = closedType.BaseType;");
        writer.Unindent();
        writer.AppendLine("}");
        writer.AppendLine("if (closedType != null)");
        writer.AppendLine("{");
        writer.Indent();
        writer.AppendLine("var method = (global::System.Reflection.MethodInfo)global::System.Reflection.MethodBase.GetMethodFromHandle(openMethod.MethodHandle, closedType.TypeHandle)!;");

        writer.AppendLine("object?[] methodArgs;");
        if (hook.HasCancellationTokenOnly)
        {
            writer.AppendLine("methodArgs = new object?[] { cancellationToken };");
        }
        else if (hook.HasContextOnly)
        {
            writer.AppendLine("methodArgs = new object?[] { context };");
        }
        else if (hook.HasContextAndCancellationToken)
        {
            writer.AppendLine("methodArgs = new object?[] { context, cancellationToken };");
        }
        else
        {
            writer.AppendLine("methodArgs = global::System.Array.Empty<object>();");
        }

        writer.AppendLine($"var result = method.Invoke({(hook.IsStatic ? "null" : "instance")}, methodArgs);");

        if (!hook.ReturnsVoid)
        {
            writer.AppendLine("if (result != null)");
            writer.AppendLine("{");
            writer.Indent();
            writer.AppendLine("await AsyncConvert.ConvertObject(result);");
            writer.Unindent();
            writer.AppendLine("}");
        }

        writer.Unindent();
        writer.AppendLine("}");
    }

    private static void GenerateOpenGenericStaticInvocation(CodeWriter writer, HookModel hook)
    {
        writer.AppendLine($"var openGenericType = typeof({hook.FullyQualifiedTypeName});");
        writer.AppendLine("Type? targetType = context.ClassType;");
        writer.AppendLine("MethodInfo? method = null;");
        writer.AppendLine();
        writer.AppendLine("// Walk up the inheritance chain to find the closed generic type that matches the open generic definition");
        writer.AppendLine("while (targetType != null && method == null)");
        writer.AppendLine("{");
        writer.Indent();
        writer.AppendLine("if (targetType.IsGenericType && targetType.GetGenericTypeDefinition() == openGenericType)");
        writer.AppendLine("{");
        writer.Indent();
        writer.AppendLine($"method = targetType.GetMethod(\"{hook.MethodName}\", global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.Static | global::System.Reflection.BindingFlags.DeclaredOnly);");
        writer.Unindent();
        writer.AppendLine("}");
        writer.AppendLine("targetType = targetType.BaseType;");
        writer.Unindent();
        writer.AppendLine("}");
        writer.AppendLine();
        writer.AppendLine("if (method == null)");
        writer.AppendLine("{");
        writer.Indent();
        writer.AppendLine($"throw new global::System.InvalidOperationException($\"Could not find static method '{hook.MethodName}' on type {{context.ClassType.FullName}} or its base types matching generic definition {{openGenericType.FullName}}\");");
        writer.Unindent();
        writer.AppendLine("}");

        if (hook.HasCancellationTokenOnly)
        {
            writer.AppendLine("var parameters = new object[] { cancellationToken };");
        }
        else if (hook.HasContextOnly)
        {
            writer.AppendLine("var parameters = new object[] { context };");
        }
        else if (hook.HasContextAndCancellationToken)
        {
            writer.AppendLine("var parameters = new object[] { context, cancellationToken };");
        }
        else
        {
            writer.AppendLine("var parameters = new object[0];");
        }

        writer.AppendLine(hook.ReturnsVoid
            ? "method.Invoke(null, parameters);"
            : "await AsyncConvert.ConvertObject(() => method.Invoke(null, parameters));");
    }

    private static void GenerateHookObject(CodeWriter writer, HookModel hook, bool isInstance, string bodyName)
    {
        var hookClass = GetHookClass(hook.HookType, hook.HookKind, !isInstance);

        writer.AppendLine($"new {hookClass}");
        writer.AppendLine("{");
        writer.Indent();

        if (isInstance)
        {
            writer.AppendLine($"InitClassType = typeof({hook.FullyQualifiedTypeName}),");
        }

        // Use pre-generated method info expression - append inline with proper indentation
        writer.Append("MethodInfo = ");
        AppendInlineMultilineText(writer, hook.MethodInfoExpression);
        writer.AppendLine(",");

        writer.AppendLine($"HookExecutor = {HookExecutorHelper.GetHookExecutor(hook.HookExecutorTypeName)},");
        writer.AppendLine($"Order = {hook.Order.ToString(CultureInfo.InvariantCulture)},");
        writer.AppendLine("RegistrationIndex = __registrationIndex,");
        writer.AppendLine($"Body = {bodyName}" + (isInstance ? "" : ","));

        if (!isInstance)
        {
            // Emit the path via Roslyn's literal formatter rather than hand-rolling escaping —
            // see the matching comment in TestMetadataGenerator. Hand-escaping a path into a
            // verbatim literal doubles every separator on Windows, breaking source-link resolution.
            writer.AppendLine($"FilePath = {SymbolDisplay.FormatLiteral(hook.FilePath, quote: true)},");
            writer.AppendLine($"LineNumber = {hook.LineNumber.ToString(CultureInfo.InvariantCulture)}");
        }

        writer.Unindent();
        writer.Append("}");
    }

    private static string GetHookClass(string hookType, string hookKind, bool isStatic)
    {
        return (hookType, hookKind) switch
        {
            ("Test", "Before") when !isStatic => "InstanceHookMethod",
            ("Test", "After") when !isStatic => "InstanceHookMethod",
            ("Test", "Before") => "BeforeTestHookMethod",
            ("Test", "After") => "AfterTestHookMethod",
            ("Test", "BeforeEvery") => "BeforeTestHookMethod",
            ("Test", "AfterEvery") => "AfterTestHookMethod",
            ("Class", "Before") => "BeforeClassHookMethod",
            ("Class", "After") => "AfterClassHookMethod",
            ("Class", "BeforeEvery") => "BeforeClassHookMethod",
            ("Class", "AfterEvery") => "AfterClassHookMethod",
            ("Assembly", "Before") => "BeforeAssemblyHookMethod",
            ("Assembly", "After") => "AfterAssemblyHookMethod",
            ("Assembly", "BeforeEvery") => "BeforeAssemblyHookMethod",
            ("Assembly", "AfterEvery") => "AfterAssemblyHookMethod",
            ("TestSession", "Before") => "BeforeTestSessionHookMethod",
            ("TestSession", "After") => "AfterTestSessionHookMethod",
            ("TestSession", "BeforeEvery") => "BeforeTestSessionHookMethod",
            ("TestSession", "AfterEvery") => "AfterTestSessionHookMethod",
            ("TestDiscovery", "Before") => "BeforeTestDiscoveryHookMethod",
            ("TestDiscovery", "After") => "AfterTestDiscoveryHookMethod",
            ("TestDiscovery", "BeforeEvery") => "BeforeTestDiscoveryHookMethod",
            ("TestDiscovery", "AfterEvery") => "AfterTestDiscoveryHookMethod",
            _ => "BeforeTestHookMethod"
        };
    }

    private static string GetContextTypeForBody(string hookType, string hookKind)
    {
        return (hookType, hookKind) switch
        {
            ("Test", _) => "TestContext",
            ("Class", _) => "ClassHookContext",
            ("Assembly", _) => "AssemblyHookContext",
            ("TestSession", _) => "TestSessionContext",
            ("TestDiscovery", "Before") => "BeforeTestDiscoveryContext",
            ("TestDiscovery", "After") => "TestDiscoveryContext",
            ("TestDiscovery", "BeforeEvery") => "BeforeTestDiscoveryContext",
            ("TestDiscovery", "AfterEvery") => "TestDiscoveryContext",
            _ => "TestContext"
        };
    }

    private static string GetHookIndexMethodName(HookModel hook)
    {
        var prefix = hook.HookKind is "Before" or "BeforeEvery" ? "Before" : "After";
        var suffix = hook.HookKind.Contains("Every") && hook.HookType != "TestSession" && hook.HookType != "TestDiscovery" ? "Every" : "";
        var hookType = hook.HookType;

        return $"{prefix}{suffix}{hookType}HookIndex()";
    }
}

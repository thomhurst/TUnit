using TUnit.SourceGeneration;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using TUnit.Analyzers.Extensions;
using TUnit.Core.SourceGenerator.CodeGenerators.Formatting;
using TUnit.Core.SourceGenerator.CodeGenerators.Helpers;
using TUnit.Core.SourceGenerator.CodeGenerators.Writers;
using TUnit.Core.SourceGenerator.Extensions;
using TUnit.Core.SourceGenerator.Helpers;
using TUnit.Core.SourceGenerator.Models;
using TUnit.Core.SourceGenerator.Utilities;
using TUnit.Inference;

namespace TUnit.Core.SourceGenerator.Generators;

[Generator]
public sealed partial class TestMetadataGenerator : IIncrementalGenerator
{
    private const string GeneratedNamespace = "TUnit.Generated";
    private const string InstanceMethodDataSourceAttributeName = "global::TUnit.Core.InstanceMethodDataSourceAttribute";

    private static readonly DiagnosticDescriptor GenerationErrorDescriptor = new(
        GeneratorDiagnosticIds.TestMetadataGenerationFailed,
        "Source Generation Error",
        "Failed to generate test metadata for {0}.{1}: {2}",
        "TUnit",
        DiagnosticSeverity.Error,
        true);

    /// <summary>Tracking name of the step that finds [Test] method declarations.</summary>
    public const string TestMethodSyntaxStep = "TestMethodSyntax";

    /// <summary>Tracking name of the step that generates the code for each [Test] method.</summary>
    public const string TestMethodResultsStep = "TestMethodResults";

    /// <summary>Tracking name of the step that groups non-generic test methods into per-class TestSources.</summary>
    public const string ClassTestGroupsStep = "ClassTestGroups";

    /// <summary>Tracking name of the step that finds [InheritsTests] class declarations.</summary>
    public const string InheritsTestsSyntaxStep = "InheritsTestsSyntax";

    /// <summary>Tracking name of the step that generates the inherited tests of each [InheritsTests] class.</summary>
    public const string InheritsTestsResultsStep = "InheritsTestsResults";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var enabledProvider = GenerationEnabled.CreateProvider(context);

        var generationStates = new ConditionalWeakTable<Compilation, GenerationState>();

        GenerationState GetGenerationState(Compilation compilation) =>
            generationStates.GetValue(compilation, static c => new GenerationState((CSharpCompilation)c));

        RegisterInjectedProviders(context, enabledProvider, GetGenerationState);

        // The attribute transforms only return the declaration node, which is reused across compilations
        // while its syntax tree is unchanged. Code is generated in the following Select, after the enabled
        // check, so reflection-mode builds (EnableTUnitSourceGeneration=false) skip all symbol work.
        // That Select re-runs on every compilation because tests depend on symbols in other files, but it
        // produces strings only, so the grouping and output steps below are skipped unless a test's
        // generated code actually changes.
        var testMethodResultsProvider = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                "TUnit.Core.TestAttribute",
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, _) => (MethodDeclarationSyntax)ctx.TargetNode)
            .WithTrackingName(TestMethodSyntaxStep)
            .Combine(enabledProvider)
            .Combine(context.CompilationProvider)
            .Select((data, cancellationToken) =>
            {
                var ((methodSyntax, isEnabled), compilation) = data;
                return isEnabled
                    ? GenerateTestMethod(methodSyntax, GetGenerationState(compilation), cancellationToken)
                    : null;
            })
            .WithTrackingName(TestMethodResultsStep)
            .Where(static result => result is not null);

        var inheritsTestsResultsProvider = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                "TUnit.Core.InheritsTestsAttribute",
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) => (ClassDeclarationSyntax)ctx.TargetNode)
            .WithTrackingName(InheritsTestsSyntaxStep)
            .Combine(enabledProvider)
            .Combine(context.CompilationProvider)
            .Select((data, cancellationToken) =>
            {
                var ((classSyntax, isEnabled), compilation) = data;
                return isEnabled
                    ? GenerateInheritedTests(classSyntax, GetGenerationState(compilation), cancellationToken)
                    : null;
            })
            .WithTrackingName(InheritsTestsResultsStep)
            .Where(static result => result is not null);

        // Per-class helper pipeline: collect non-generic direct test methods,
        // group by class, emit one helper per class with shared CreateInstance + batched ModuleInitializer.
        // .Collect() is a fan-in, so grouping re-runs when any test's generated code changes, but it only
        // arranges pre-generated strings. ClassTestGroup's value equality means only the changed class's
        // file is re-emitted.
        var classHelperProvider = testMethodResultsProvider
            .Select(static (result, _) => result!.PerClassMethod)
            .Where(static method => method is not null)
            .Collect()
            .SelectMany(static (methods, _) => GroupMethodsByClass(methods))
            .WithTrackingName(ClassTestGroupsStep);

        context.RegisterSourceOutput(testMethodResultsProvider,
            static (context, result) => EmitTestMethodResult(context, result!));

        context.RegisterSourceOutput(classHelperProvider,
            static (context, classGroup) => GeneratePerClassTestSource(context, classGroup));

        context.RegisterSourceOutput(inheritsTestsResultsProvider,
            static (context, classResult) =>
            {
                foreach (var result in classResult!.Methods)
                {
                    EmitTestMethodResult(context, result);
                }
            });
    }

    /// <summary>
    /// Per-compilation state shared by every test generated from one compilation.
    /// It holds symbols and semantic models, so it must never be captured by a value that flows through the
    /// incremental pipeline: that would keep the compilation alive and break the pipeline's value equality.
    /// </summary>
    private sealed class GenerationState
    {
        private readonly ConcurrentDictionary<INamedTypeSymbol, ClassLevelCode> _classCode = new(SymbolEqualityComparer.Default);

        // Test methods arrive grouped by syntax tree, so remembering the last semantic model avoids
        // creating one per method without holding a model for every tree for the compilation's lifetime.
        // Unsynchronized on purpose: a race only costs an extra GetSemanticModel call, because the value is
        // read into a local and its syntax tree is checked before use.
        private SemanticModel? _lastSemanticModel;

        public GenerationState(CSharpCompilation compilation)
        {
            CompilationContext = new CompilationContext(compilation, new AttributeWriter(compilation), new WellKnownTypes(compilation));
        }

        public CompilationContext CompilationContext { get; }

        public SemanticModel? GetSemanticModel(SyntaxTree syntaxTree)
        {
            var compilation = CompilationContext.Compilation;
            // The node comes from this compilation's own attribute pipeline, so its tree should always be
            // present. The guard avoids an ArgumentException from GetSemanticModel if that ever changes.
            if (!compilation.ContainsSyntaxTree(syntaxTree))
            {
                return null;
            }

            var semanticModel = _lastSemanticModel;
            if (semanticModel is null || semanticModel.SyntaxTree != syntaxTree)
            {
                semanticModel = compilation.GetSemanticModel(syntaxTree);
                _lastSemanticModel = semanticModel;
            }

            return semanticModel;
        }

        public ClassLevelCode GetClassLevelCode(INamedTypeSymbol typeSymbol) =>
            _classCode.TryGetValue(typeSymbol, out var code)
                ? code
                : _classCode.GetOrAdd(typeSymbol, CreateClassLevelCode(typeSymbol, CompilationContext));
    }

    /// <summary>
    /// The generated code shared by every test method of one class in the per-class TestSource.
    /// </summary>
    private sealed class ClassLevelCode
    {
        public required string ClassFullyQualified { get; init; }
        public required string TestSourceName { get; init; }
        public required string InstanceFactoryBodyCode { get; init; }
        public required string ReflectionFieldAccessorsCode { get; init; }
        public required string ClassMetadataExpression { get; init; }
        public string? ClassDataSourcesCode { get; init; }
    }

    private static ClassLevelCode CreateClassLevelCode(INamedTypeSymbol typeSymbol, CompilationContext compilationContext)
    {
        var className = typeSymbol.GloballyQualified();

        return new ClassLevelCode
        {
            ClassFullyQualified = className,
            TestSourceName = FileNameHelper.GetSafeTestSourceName(typeSymbol),
            InstanceFactoryBodyCode = InstanceFactoryGenerator.GenerateInstanceFactoryBody(typeSymbol),
            ReflectionFieldAccessorsCode = PreGenerateReflectionFieldAccessors(typeSymbol, compilationContext),
            ClassMetadataExpression = MetadataGenerationHelper.GenerateClassMetadataGetOrAddWithParentExpression(typeSymbol, 0),
            ClassDataSourcesCode = PreGenerateClassDataSourcesExpression(typeSymbol, compilationContext),
        };
    }

    private static void EmitTestMethodResult(SourceProductionContext context, TestMethodGenerationResult result)
    {
        if (result.Source is { } source)
        {
            context.AddSource(source.HintName, SourceText.From(source.SourceCode, Encoding.UTF8));
        }
        else if (result.Error is { } error)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                GenerationErrorDescriptor,
                error.ToLocation(),
                error.ClassName,
                error.MethodName,
                error.Details));
        }
    }

    private static TestMethodGenerationResult? GenerateTestMethod(
        MethodDeclarationSyntax methodSyntax,
        GenerationState state,
        CancellationToken cancellationToken)
    {
        if (state.GetSemanticModel(methodSyntax.SyntaxTree)?.GetDeclaredSymbol(methodSyntax, cancellationToken) is not IMethodSymbol methodSymbol)
        {
            return null;
        }

        var testMethod = GetTestMethodMetadata(methodSyntax, methodSymbol, state.CompilationContext);

        if (testMethod is null)
        {
            return null;
        }

        // Generic tests get a standalone source file each. Non-generic tests declared directly on the
        // class are emitted together in the per-class TestSource.
        if (testMethod.IsGenericType || testMethod.IsGenericMethod)
        {
            return GenerateTestMethodSource(testMethod);
        }

        try
        {
            return new TestMethodGenerationResult
            {
                PerClassMethod = PreGeneratePerClassMethodCode(testMethod, state.GetClassLevelCode(testMethod.TypeSymbol))
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new TestMethodGenerationResult
            {
                Error = TestGenerationError.Create(
                    testMethod.TypeSymbol.Name,
                    testMethod.MethodSymbol.Name,
                    ex.ToString(),
                    testMethod.MethodSymbol.Locations.FirstOrDefault())
            };
        }
    }

    private static InheritsTestsClassResult? GenerateInheritedTests(
        ClassDeclarationSyntax classSyntax,
        GenerationState state,
        CancellationToken cancellationToken)
    {
        if (state.GetSemanticModel(classSyntax.SyntaxTree)?.GetDeclaredSymbol(classSyntax, cancellationToken) is not INamedTypeSymbol classSymbol)
        {
            return null;
        }

        if (classSymbol.IsAbstract)
        {
            return null;
        }

        var results = new List<TestMethodGenerationResult>();

        var inheritedTestMethods = CollectInheritedTestMethods(classSymbol);

        foreach (var method in inheritedTestMethods)
        {
            var testAttribute = method.GetAttributes().FirstOrDefault(a => a.IsTestAttribute());

            if (testAttribute == null)
            {
                continue;
            }

            var concreteMethod = FindConcreteMethodImplementation(classSymbol, method);

            // Calculate inheritance depth using concrete method if available
            var methodToCheck = concreteMethod ?? method;
            var inheritanceDepth = CalculateInheritanceDepth(classSymbol, methodToCheck);

            // Skip methods declared directly on this class (inheritance depth = 0)
            // Those are already handled by the regular test method registration
            if (inheritanceDepth == 0)
            {
                continue;
            }
            var location = GetTestMethodSourceLocation(method, testAttribute, classSyntax);

            // If the method is from a generic base class, use the constructed version from the inheritance hierarchy
            var typeForMetadata = classSymbol;
            if (method.ContainingType.IsGenericType && method.ContainingType.IsDefinition)
            {
                // Find the constructed generic type in the inheritance chain
                var baseType = classSymbol.BaseType;
                while (baseType != null)
                {
                    if (baseType.IsGenericType &&
                        SymbolEqualityComparer.Default.Equals(baseType.OriginalDefinition, method.ContainingType))
                    {
                        typeForMetadata = baseType;
                        break;
                    }
                    baseType = baseType.BaseType;
                }
            }

            var testMethodMetadata = new TestMethodMetadata
            {
                MethodSymbol = concreteMethod ?? method, // Use concrete method if found, otherwise base method
                TypeSymbol = typeForMetadata, // Use constructed generic base if applicable
                FilePath = location.FilePath,
                LineNumber = location.LineNumber,
                StartColumnNumber = location.StartColumnNumber,
                EndLineNumber = location.EndLineNumber,
                EndColumnNumber = location.EndColumnNumber,
                CompilationContext = state.CompilationContext,
                IsGenericType = typeForMetadata.IsGenericType,
                IsGenericMethod = (concreteMethod ?? method).IsGenericMethod,
                MethodAttributes = (concreteMethod ?? method).GetAttributes(), // Use concrete method attributes
                InheritanceDepth = inheritanceDepth
            };

            results.Add(GenerateTestMethodSource(testMethodMetadata));
        }

        return new InheritsTestsClassResult(results.ToEquatableArray());
    }

    private static TestMethodMetadata? GetTestMethodMetadata(MethodDeclarationSyntax methodSyntax, IMethodSymbol methodSymbol, CompilationContext compilationContext)
    {
        var containingType = methodSymbol.ContainingType;

        if (containingType == null)
        {
            return null;
        }

        var testAttribute = methodSymbol.GetRequiredTestAttribute();

        if (containingType.IsAbstract)
        {
            return null;
        }

        // Skip types nested inside open generic containing types
        // These can't be instantiated without knowing the outer type's type arguments
        if (HasOpenGenericContainingType(containingType))
        {
            return null;
        }

        var isGenericType = containingType is { IsGenericType: true, TypeParameters.Length: > 0 };
        var isGenericMethod = methodSymbol is { IsGenericMethod: true };

        var location = GetTestMethodSourceLocation(methodSyntax, testAttribute);

        return new TestMethodMetadata
        {
            MethodSymbol = methodSymbol,
            TypeSymbol = containingType,
            FilePath = location.FilePath,
            LineNumber = location.LineNumber,
            StartColumnNumber = location.StartColumnNumber,
            EndLineNumber = location.EndLineNumber,
            EndColumnNumber = location.EndColumnNumber,
            CompilationContext = compilationContext,
            IsGenericType = isGenericType,
            IsGenericMethod = isGenericMethod,
            MethodAttributes = methodSymbol.GetAttributes()
        };
    }

    private static bool HasOpenGenericContainingType(INamedTypeSymbol type)
    {
        var current = type.ContainingType;
        while (current != null)
        {
            if (current is { IsGenericType: true, TypeParameters.Length: > 0 })
            {
                return true;
            }
            current = current.ContainingType;
        }
        return false;
    }

    private static int CalculateInheritanceDepth(INamedTypeSymbol testClass, IMethodSymbol testMethod)
    {
        var methodContainingType = testMethod.ContainingType.OriginalDefinition;
        var testClassOriginal = testClass.OriginalDefinition;

        if (SymbolEqualityComparer.Default.Equals(methodContainingType, testClassOriginal))
        {
            return 0;
        }

        var depth = 0;
        var currentType = testClass.BaseType;

        while (currentType != null)
        {
            depth++;
            var currentTypeOriginal = currentType.OriginalDefinition;
            if (SymbolEqualityComparer.Default.Equals(methodContainingType, currentTypeOriginal))
            {
                return depth;
            }
            currentType = currentType.BaseType;
        }

        return depth;
    }

    /// <summary>
    /// Generates the standalone source file for a generic or inherited test method.
    /// </summary>
    private static TestMethodGenerationResult GenerateTestMethodSource(TestMethodMetadata testMethod)
    {
        try
        {
            var writer = new CodeWriter();
            GenerateFileHeader(writer);
            GenerateTestMetadata(writer, testMethod);

            var fileName = FileNameHelper.GetDeterministicFileNameForMethod(testMethod.TypeSymbol, testMethod.MethodSymbol);
            return new TestMethodGenerationResult { Source = new GeneratedTestSource(fileName, writer.ToString()) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new TestMethodGenerationResult
            {
                Error = TestGenerationError.Create(
                    testMethod.TypeSymbol.Name,
                    testMethod.MethodSymbol.Name,
                    ex.ToString(), // Use ToString() to get full stack trace for debugging
                    testMethod.MethodSymbol.Locations.FirstOrDefault())
            };
        }
    }

    private static void GenerateFileHeader(CodeWriter writer)
    {
        writer.AppendLine("#nullable enable");
        writer.AppendLine();
        writer.AppendLine();
        writer.AppendLine($"namespace {GeneratedNamespace};");
        writer.AppendLine();
    }

    private static void GenerateTestMetadata(CodeWriter writer, TestMethodMetadata testMethod)
    {
        var className = testMethod.TypeSymbol.GloballyQualified();

        // Generate unique class name using same pattern as filename (without .g.cs extension)
        var uniqueClassName = FileNameHelper.GetDeterministicFileNameForMethod(testMethod.TypeSymbol, testMethod.MethodSymbol)
            .Replace(".g.cs", "_TestSource");

        List<ConcreteInstantiation> concreteInstantiations;
        List<string> classConstraintViolations = [];

        if (!testMethod.IsGenericType && !testMethod.IsGenericMethod)
        {
            // Non-generic inherited test — create a single concrete instantiation for the class type
            concreteInstantiations =
            [
                new ConcreteInstantiation
                {
                    ConcreteClassName = className,
                    TypeArguments = [],
                    ClassTypeArgs = [],
                    MethodTypeArgs = [],
                    TestName = testMethod.MethodSymbol.Name,
                    MethodName = testMethod.MethodSymbol.Name,
                }
            ];
        }
        else
        {
            // Collect all concrete type instantiations for this generic test method
            concreteInstantiations = CollectConcreteInstantiations(testMethod, className, out classConstraintViolations, out var hadConcreteInstantiations, out var hadClassTypeArguments);

            if (concreteInstantiations.Count == 0 && classConstraintViolations.Count == 0)
            {
                // Successfully inferred types may have no matching method rows after filtering.
                if (hadConcreteInstantiations)
                {
                    return;
                }

                // An open generic template without data is not a runnable test. A class with data,
                // however, must not silently disappear when only its runtime rows reveal the types.
                var hasClassData = testMethod.TypeSymbol.GetAttributesIncludingBaseTypes().Any(a =>
                    a.AttributeClass is { } attributeClass && DataSourceAttributeHelper.IsDataSourceAttribute(attributeClass));
                // Nor may a non-generic method of a generic class whose own data sources leave the class types unknown
                // (#7885); reflection mode reports the same failure.
                var classDataIsTypeFree = !testMethod.TypeSymbol.GetAttributesIncludingBaseTypes().Any(a =>
                    a.AttributeClass is { } attributeClass && DataSourceAttributeHelper.IsDataSourceAttribute(attributeClass)
                    && !ClassRowSuppliesNoTypeArguments(testMethod.TypeSymbol, a, testMethod.CompilationContext.Compilation, includePartialRows: true));
                var hasUninferredMethodData = classDataIsTypeFree && !hadClassTypeArguments && testMethod is { IsGenericType: true, IsGenericMethod: false }
                    && !testMethod.TypeSymbol.GetAttributes().Any(a => a.AttributeClass?.IsOrInherits("global::TUnit.Core.GenerateGenericTestAttribute") is true)
                    && MethodParametersReferenceTypeParameters(testMethod)
                    // Declared member rows only, as reflection mode reports them: literal rows and other sources keep
                    // their own handling (a by-ref [Arguments(null)] row registers no test, #7141).
                    && testMethod.MethodAttributes.Any(a => DataSourceAttributeHelper.IsOrInheritsBuiltIn(a.AttributeClass, "MethodDataSourceAttribute"))
                    && testMethod.MethodAttributes.All(a => a.AttributeClass is not { } attributeClass || !DataSourceAttributeHelper.IsDataSourceAttribute(attributeClass)
                        || DataSourceAttributeHelper.IsArguments(attributeClass) || DataSourceAttributeHelper.IsOrInheritsBuiltIn(attributeClass, "MethodDataSourceAttribute"));
                if (!hadClassTypeArguments && !hasClassData && !hasUninferredMethodData)
                {
                    return;
                }

                classConstraintViolations.Add(hasUninferredMethodData
                    ? GenericClassInferencePolicy.UninferredClassTypesMessage
                    : hadClassTypeArguments && testMethod.IsGenericMethod
                    ? $"The type arguments of generic test method '{testMethod.MethodSymbol.Name}' cannot be inferred at compile time from its data sources. " +
                      "Use [GenerateGenericTest] on the method to specify its type arguments."
                    : "The generic test class type arguments cannot be inferred at compile time from its data sources. " +
                    "Source-generated mode requires concrete types to preserve Native AOT compatibility. " +
                    "Use [GenerateGenericTest] to specify the class type arguments.");
            }
        }

        // Group instantiations by concrete class type for TestEntry<T> emission
        var groupedByConcreteClass = concreteInstantiations
            .GroupBy(ci => ci.ConcreteClassName)
            .ToList();

        writer.AppendLine("[global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverageAttribute]");
        writer.AppendLine($"[global::System.CodeDom.Compiler.GeneratedCode(\"TUnit\", \"{typeof(TestMetadataGenerator).Assembly.GetName().Version}\")]");
        writer.AppendLine($"internal static class {uniqueClassName}");
        writer.AppendLine("{");
        writer.Indent();

        // Shared ClassMetadata + classType as static fields + inlined MethodMetadata
        var compilation = testMethod.CompilationContext.Compilation;
        var classMetadataExpr = MetadataGenerationHelper.GenerateClassMetadataGetOrAddWithParentExpression(testMethod.TypeSymbol, writer.IndentLevel);
        writer.AppendLine($"private static readonly global::TUnit.Core.ClassMetadata __classMetadata = {classMetadataExpr};");
        writer.AppendLine($"private static readonly global::System.Type __classType = typeof({className});");
        writer.AppendLine($"private static readonly global::TUnit.Core.MethodMetadata __mm_0 = {GenerateMethodMetadataFactoryCall(testMethod.MethodSymbol)};");

        // Emit per-group helpers and TestEntry arrays
        var registrationIndex = 0;
        foreach (var group in groupedByConcreteClass)
        {
            var concreteClassName = group.Key;
            var entries = group.ToList();
            var groupIndex = registrationIndex;

            // Required members must keep their constructor/initializer values. Cache reflection once
            // per concrete class, rather than overwriting members in a C# object initializer.
            var constructedType = entries[0].ClassTypeArgs.Length > 0
                ? testMethod.TypeSymbol.Construct(entries[0].ClassTypeArgs)
                : testMethod.TypeSymbol;
            var requiredConstructorCache = $"__requiredConstructor_{groupIndex.ToString(CultureInfo.InvariantCulture)}";
            if (testMethod.IsGenericType && entries[0].HasParameterizedConstructor &&
                !InstanceFactoryGenerator.HasClassConstructorAttribute(testMethod.TypeSymbol))
            {
                InstanceFactoryGenerator.GenerateRequiredConstructorCache(writer, constructedType,
                    GetClassRowConstructor(constructedType), requiredConstructorCache);
            }

            // CreateInstance for this concrete type
            PreserveInheritedPropertyProviders(writer, constructedType, testMethod.CompilationContext);
            writer.AppendLine($"private static {concreteClassName} __CreateInstance_{groupIndex.ToString(CultureInfo.InvariantCulture)}(global::System.Type[] typeArgs, object?[] args)");
            writer.AppendLine("{");
            writer.Indent();
            EmitConcreteInstanceCreation(writer, testMethod, concreteClassName, entries[0], requiredConstructorCache);
            writer.Unindent();
            writer.AppendLine("}");

            // Bind inherited calls through their constructed declaring type. Calling through
            // the derived type can select a different overload after generic substitution.
            var invocationType = constructedType;
            for (var current = constructedType; current != null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition,
                        testMethod.MethodSymbol.ContainingType.OriginalDefinition))
                {
                    invocationType = current;
                    break;
                }
            }

            // Invoke switch for this concrete type
            PreserveMethodArgumentProviders(writer, invocationType, testMethod.MethodSymbol, entries, testMethod.CompilationContext);
            writer.AppendLine($"private static global::System.Threading.Tasks.ValueTask __Invoke_{groupIndex.ToString(CultureInfo.InvariantCulture)}({invocationType.GloballyQualified()} instance, int methodIndex, object?[] args, global::System.Threading.CancellationToken cancellationToken)");
            writer.AppendLine("{");
            writer.Indent();
            if (entries.Count == 1)
            {
                EmitConcreteInvokeBody(writer, testMethod, entries[0]);
            }
            else
            {
                writer.AppendLine("switch (methodIndex)");
                writer.AppendLine("{");
                writer.Indent();
                for (var i = 0; i < entries.Count; i++)
                {
                    writer.AppendLine($"case {i.ToString(CultureInfo.InvariantCulture)}:");
                    writer.AppendLine("{");
                    writer.Indent();
                    EmitConcreteInvokeBody(writer, testMethod, entries[i]);
                    writer.Unindent();
                    writer.AppendLine("}");
                }
                writer.AppendLine("default:");
                writer.Indent();
                writer.AppendLine("throw new global::System.ArgumentOutOfRangeException(nameof(methodIndex));");
                writer.Unindent();
                writer.Unindent();
                writer.AppendLine("}");
            }
            writer.Unindent();
            writer.AppendLine("}");

            // Attributes switch for this group
            writer.AppendLine($"private static global::System.Attribute[] __Attributes_{groupIndex.ToString(CultureInfo.InvariantCulture)}(int groupIndex)");
            writer.AppendLine("{");
            writer.Indent();
            if (entries.Count == 1)
            {
                EmitConcreteAttributeFactory(writer, testMethod, entries[0]);
            }
            else
            {
                writer.AppendLine("switch (groupIndex)");
                writer.AppendLine("{");
                writer.Indent();
                for (var i = 0; i < entries.Count; i++)
                {
                    writer.AppendLine($"case {i.ToString(CultureInfo.InvariantCulture)}:");
                    writer.AppendLine("{");
                    writer.Indent();
                    EmitConcreteAttributeFactory(writer, testMethod, entries[i]);
                    writer.Unindent();
                    writer.AppendLine("}");
                }
                writer.AppendLine("default:");
                writer.Indent();
                writer.AppendLine("throw new global::System.ArgumentOutOfRangeException(nameof(groupIndex));");
                writer.Unindent();
                writer.Unindent();
                writer.AppendLine("}");
            }
            writer.Unindent();
            writer.AppendLine("}");

            // TestEntry array — entries built via the shared TestEntryFactory so each call site
            // is a single factory call instead of a large object initializer (#6227)
            writer.AppendLine($"public static readonly global::TUnit.Core.TestEntry<{concreteClassName}>[] Entries_{groupIndex.ToString(CultureInfo.InvariantCulture)} = new global::TUnit.Core.TestEntry<{concreteClassName}>[]");
            writer.AppendLine("{");
            writer.Indent();
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                writer.AppendLine($"global::TUnit.Core.TestEntryFactory.Create<{concreteClassName}>(");
                writer.Indent();
                EmitTestEntryFields(writer, testMethod, entry, i, groupIndex);
                writer.Unindent();
            }
            writer.Unindent();
            writer.AppendLine("};");

            registrationIndex++;
        }

        if (classConstraintViolations.Count > 0)
        {
            EmitClassConstraintViolationEntries(writer, testMethod, classConstraintViolations);
        }

        writer.Unindent();
        writer.AppendLine("}");

        registrationIndex = 0;
        foreach (var group in groupedByConcreteClass)
        {
            var concreteClassName = group.Key;
            EmitRegistrationField(writer, $"{uniqueClassName}_{registrationIndex.ToString(CultureInfo.InvariantCulture)}",
                $"global::TUnit.Core.SourceRegistrar.RegisterEntries<{concreteClassName}>(static () => {uniqueClassName}.Entries_{registrationIndex.ToString(CultureInfo.InvariantCulture)})");
            registrationIndex++;
        }

        if (classConstraintViolations.Count > 0)
        {
            EmitRegistrationField(writer, $"{uniqueClassName}_ConstraintViolations",
                $"global::TUnit.Core.SourceRegistrar.RegisterGenericConstraintViolations(typeof({className}), static () => {uniqueClassName}.ConstraintViolations)");
        }
    }

    private static IEnumerable<AttributeData> GetConstraintViolationAttributes(TestMethodMetadata testMethod) =>
        GetConstraintViolationInheritedAttributes(GetOverrideChain(testMethod.MethodSymbol))
            .Concat(GetConstraintViolationInheritedAttributes(testMethod.TypeSymbol.GetSelfAndBaseTypes()))
            .Concat(testMethod.TypeSymbol.ContainingAssembly.GetAttributes())
            .Where(attribute => !DataSourceAttributeHelper.IsDataSourceAttribute(attribute.AttributeClass));

    /// <summary>
    /// Attributes an overriding test method inherits from the methods it overrides, as
    /// <c>MethodInfo.GetCustomAttributes(inherit: true)</c> returns them in reflection mode: honours
    /// <c>AttributeUsage.Inherited</c>, and an attribute without <c>AllowMultiple</c> already declared
    /// lower in the chain hides the base one. Data sources are excluded because method rows come only
    /// from the declaring method in both modes (#7785).
    /// </summary>
    private static IEnumerable<AttributeData> GetAttributesInheritedFromOverriddenMethods(IMethodSymbol method)
    {
        if (method.OverriddenMethod is null)
        {
            return [];
        }

        // The helper yields every attribute declared on the first scope (the test method) first.
        return GetConstraintViolationInheritedAttributes(GetOverrideChain(method))
            .Skip(method.GetAttributes().Length)
            .Where(attribute => !DataSourceAttributeHelper.IsDataSourceAttribute(attribute.AttributeClass));
    }

    /// <summary>
    /// The test method's own attributes followed by those inherited from overridden methods.
    /// </summary>
    private static IEnumerable<AttributeData> GetMethodAttributesIncludingOverridden(TestMethodMetadata testMethod)
        => testMethod.MethodSymbol.OverriddenMethod is null
            ? testMethod.MethodAttributes
            : testMethod.MethodAttributes.Concat(GetAttributesInheritedFromOverriddenMethods(testMethod.MethodSymbol));

    private static IEnumerable<IMethodSymbol> GetOverrideChain(IMethodSymbol method)
    {
        for (IMethodSymbol? current = method; current is not null; current = current.OverriddenMethod)
        {
            yield return current;
        }
    }

    private static IEnumerable<AttributeData> GetConstraintViolationInheritedAttributes(IEnumerable<ISymbol> scopes)
    {
        // Match GetCustomAttributes(inherit: true) for both types and overridden methods.
        // This is used by both reflection discovery
        // and the inaccessible-attribute accessor. Occurrence indices must see the same list.
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var isDeclaredScope = true;
        foreach (var current in scopes)
        {
            var declared = current.GetAttributes();
            foreach (var attribute in declared)
            {
                if (attribute.AttributeClass is not { } attributeType)
                {
                    continue;
                }

                var usage = attributeType.GetAttributes()
                    .FirstOrDefault(candidate => candidate.AttributeClass?.ToDisplayString() == "System.AttributeUsageAttribute");
                var inherited = true;
                var allowMultiple = false;
                if (usage is not null)
                {
                    foreach (var argument in usage.NamedArguments)
                    {
                        if (argument.Key == "Inherited") inherited = (bool)argument.Value.Value!;
                        if (argument.Key == "AllowMultiple") allowMultiple = (bool)argument.Value.Value!;
                    }
                }

                if (isDeclaredScope
                    || (inherited && (allowMultiple || !seen.Contains(attributeType))))
                {
                    yield return attribute;
                }
            }

            foreach (var attribute in declared)
            {
                if (attribute.AttributeClass is { } attributeType) seen.Add(attributeType);
            }
            isDeclaredScope = false;
        }
    }

    private static void WriteConstraintViolationAttributes(CodeWriter writer, TestMethodMetadata testMethod, AttributeData[] attributes)
    {
        var compilation = testMethod.CompilationContext.Compilation;
        var occurrences = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        var first = true;
        foreach (var attribute in attributes)
        {
            if (!first)
            {
                writer.AppendLine(",");
            }
            first = false;
            var attributeType = attribute.AttributeClass!;
            // Reflection matches generic definitions, so count all constructed forms together.
            var attributeDefinition = attributeType.OriginalDefinition;
            occurrences.TryGetValue(attributeDefinition, out var occurrence);
            occurrences[attributeDefinition] = occurrence + 1;
            if (CanConstructConstraintViolationAttribute(attribute, compilation))
            {
                testMethod.CompilationContext.AttributeWriter.WriteAttribute(writer, attribute);
            }
            else
            {
                // Private custom filter attributes cannot be named by the top-level source. The
                // existing metadata accessor preserves their actual constructor logic and values.
                var metadataName = attributeType.MetadataName;
                for (var containing = attributeType.ContainingType; containing is not null; containing = containing.ContainingType)
                {
                    metadataName = containing.MetadataName + "+" + metadataName;
                }
                if (!attributeType.ContainingNamespace.IsGlobalNamespace)
                {
                    metadataName = attributeType.ContainingNamespace.ToDisplayString() + "." + metadataName;
                }
                // Only attributes of this type are constructed, so unrelated data sources cannot throw (#7671).
                writer.Append($"global::TUnit.Core.Extensions.MetadataExtensions.GetCustomAttribute(__mm_0, {SymbolDisplay.FormatLiteral(metadataName, quote: true)}, {occurrence.ToString(CultureInfo.InvariantCulture)})!");
            }
        }
    }

    private static bool CanConstructConstraintViolationAttribute(AttributeData attribute, Compilation compilation) =>
        attribute.AttributeClass is { } attributeType
        && compilation.IsSymbolAccessibleWithin(attributeType, compilation.Assembly)
        && attribute.AttributeConstructor is { } constructor
        && compilation.IsSymbolAccessibleWithin(constructor, compilation.Assembly)
        && attribute.ConstructorArguments.All(argument => CanAccessAttributeArgument(argument, compilation))
        && attribute.NamedArguments.All(argument => CanAccessAttributeArgument(argument.Value, compilation));

    private static bool CanAccessAttributeArgument(TypedConstant argument, Compilation compilation)
    {
        if (argument.Type is { } argumentType
            && !compilation.IsSymbolAccessibleWithin(argumentType, compilation.Assembly))
        {
            return false;
        }

        if (argument is { Kind: TypedConstantKind.Type, Value: ITypeSymbol type })
        {
            return compilation.IsSymbolAccessibleWithin(type, compilation.Assembly);
        }

        return argument.Kind != TypedConstantKind.Array || argument.IsNull
            || argument.Values.All(value => CanAccessAttributeArgument(value, compilation));
    }

    private static bool AttributeRequiresUnsafeContext(AttributeData attribute) =>
        attribute.ConstructorArguments.Any(RequiresUnsafeContext)
        || attribute.NamedArguments.Any(argument => RequiresUnsafeContext(argument.Value));

    private static bool RequiresUnsafeContext(TypedConstant argument) =>
        argument.Kind == TypedConstantKind.Array
            ? !argument.IsNull && argument.Values.Any(RequiresUnsafeContext)
            : argument.Value is ITypeSymbol type && RequiresUnsafeContext(type);

    private static bool RequiresUnsafeContext(ITypeSymbol type) => type switch
    {
        IPointerTypeSymbol => true,
        IFunctionPointerTypeSymbol => true,
        IArrayTypeSymbol array => RequiresUnsafeContext(array.ElementType),
        _ => false
    };

    /// <summary>
    /// Emits the test method's class type arguments that break the class's generic constraints. A
    /// <c>TestEntry&lt;T&gt;</c> cannot be emitted for such a closed type, so the entry is registered
    /// against the open generic type and the engine reports one failed test per message, the same
    /// failures reflection mode reports (#7107).
    /// </summary>
    private static void EmitClassConstraintViolationEntries(CodeWriter writer, TestMethodMetadata testMethod, List<string> messages)
    {
        writer.AppendLine("public static readonly global::TUnit.Core.GenericConstraintViolationEntry[] ConstraintViolations = new global::TUnit.Core.GenericConstraintViolationEntry[]");
        writer.AppendLine("{");
        writer.Indent();
        writer.AppendLine("new global::TUnit.Core.GenericConstraintViolationEntry");
        writer.AppendLine("{");
        writer.Indent();
        writer.AppendLine($"MethodName = \"{EscapeString(testMethod.MethodSymbol.Name)}\",");
        writer.AppendLine($"FilePath = {SymbolDisplay.FormatLiteral(testMethod.FilePath ?? "", quote: true)},");
        writer.AppendLine($"LineNumber = {testMethod.LineNumber.ToString(CultureInfo.InvariantCulture)},");
        writer.AppendLine("MethodMetadata = __mm_0,");
        var attributes = GetConstraintViolationAttributes(testMethod)
            .Where(testMethod.CompilationContext.AttributeWriter.CanWriteAttribute).ToArray();
        var requiresUnsafe = attributes.Any(attribute =>
            CanConstructConstraintViolationAttribute(attribute, testMethod.CompilationContext.Compilation)
            && AttributeRequiresUnsafeContext(attribute));
        if (requiresUnsafe)
        {
            writer.AppendLine("AttributeFactory = __CreateConstraintViolationAttributes,");
        }
        else
        {
            writer.AppendLine("AttributeFactory = static () => global::System.Array.FindAll(new global::System.Attribute[]");
            writer.AppendLine("{");
            writer.Indent();
            WriteConstraintViolationAttributes(writer, testMethod, attributes);
            writer.Unindent();
            writer.AppendLine("}, static attribute => attribute is not null),");
        }
        writer.AppendLine($"Messages = new string[] {{ {string.Join(", ", messages.Select(m => $"\"{EscapeString(m)}\""))} }},");
        writer.Unindent();
        writer.AppendLine("},");
        writer.Unindent();
        writer.AppendLine("};");

        if (requiresUnsafe)
        {
            // Limit the unsafe context to attribute construction: mixed valid entries can contain awaits.
            writer.AppendLine("private static unsafe global::System.Attribute[] __CreateConstraintViolationAttributes() => global::System.Array.FindAll(new global::System.Attribute[]");
            writer.AppendLine("{");
            writer.Indent();
            WriteConstraintViolationAttributes(writer, testMethod, attributes);
            writer.Unindent();
            writer.AppendLine("}, static attribute => attribute is not null);");
        }
    }

    /// <summary>
    /// The failure of a method-level [Arguments] row whose inferred class type arguments no class-level
    /// [Arguments] row infers. Keep in step with <c>ReflectionTestDataCollector.NoClassRowForMethodRowMessage</c>
    /// in TUnit.Engine, so both modes report the same message (#7118).
    /// </summary>
    private const string NoClassRowForMethodRowMessage =
        "This method-level [Arguments] row infers class type arguments that none of the class-level data rows infer, " +
        "so no class row supplies the constructor arguments for this instantiation. " +
        "Add a class-level row with matching types, or change the method row to match an existing class row.";

    /// <summary>
    /// Represents a single concrete instantiation of a generic test.
    /// </summary>
    private sealed class ConcreteInstantiation
    {
        public required string ConcreteClassName { get; init; }
        public required ITypeSymbol[] TypeArguments { get; init; }
        public required ITypeSymbol[] ClassTypeArgs { get; init; }
        public required ITypeSymbol[] MethodTypeArgs { get; init; }
        public required string TestName { get; init; }
        public required string MethodName { get; init; }
        public AttributeData? SpecificArgumentsAttribute { get; init; }

        /// <summary>
        /// True when <see cref="SpecificArgumentsAttribute"/> is a class-level [Arguments] row
        /// rather than a method-level data source.
        /// </summary>
        public bool SpecificIsClassRow { get; init; }

        /// <summary>
        /// Further method-level [Arguments] rows that infer the same type arguments as
        /// <see cref="SpecificArgumentsAttribute"/>. They share this instantiation, so each row
        /// still yields its own test instead of being dropped as a duplicate type combination.
        /// </summary>
        public List<AttributeData>? AdditionalArgumentsAttributes { get; set; }

        /// <summary>
        /// Further class-level [Arguments] rows that infer the same class type arguments. The engine
        /// multiplies them by the method rows, so every class row runs against every method row (#7106).
        /// </summary>
        public List<AttributeData>? AdditionalClassArgumentsAttributes { get; set; }

        public bool HasParameterizedConstructor { get; init; }

        /// <summary>
        /// Set when data attributes, <c>[GenerateGenericTest]</c> or <c>IInfersType&lt;T&gt;</c> inferred
        /// method type arguments that break the method's generic constraints. The entry cannot call
        /// the method, so each violation reports its rows as failed tests (matching reflection mode)
        /// instead of being dropped. All violations of one concrete class share one entry.
        /// </summary>
        public List<MethodConstraintViolation>? MethodConstraintViolations { get; init; }

        public bool HasMergedRows => AdditionalArgumentsAttributes is not null || AdditionalClassArgumentsAttributes is not null;

        /// <summary>
        /// Set when only method-level [Arguments] rows inferred this instantiation's class type arguments,
        /// although the class has class-level [Arguments] rows and none of them infers these types. No class
        /// row supplies the constructor arguments, so the entry's tests fail with
        /// <see cref="NoClassRowForMethodRowMessage"/> instead of running on an instance built from the
        /// method row's values (#7118).
        /// </summary>
        public bool HasNoClassRow { get; set; }

        /// <summary>
        /// True when at least one method-level row is scoped to this instantiation.
        /// </summary>
        public bool HasMethodRows => (SpecificArgumentsAttribute is not null && !SpecificIsClassRow) || AdditionalArgumentsAttributes is not null;

        /// <summary>
        /// True when at least one class-level row is scoped to this instantiation.
        /// </summary>
        public bool HasClassRows => (SpecificArgumentsAttribute is not null && SpecificIsClassRow) || AdditionalClassArgumentsAttributes is not null;

        public bool IsSpecificMethodDataSource(AttributeData attribute) =>
            SpecificArgumentsAttribute is not null
            && ((!SpecificIsClassRow && AreSameAttribute(attribute, SpecificArgumentsAttribute))
                || ContainsSameAttribute(AdditionalArgumentsAttributes, attribute));

        public bool IsSpecificClassDataSource(AttributeData attribute) =>
            SpecificArgumentsAttribute is not null
            && ((SpecificIsClassRow && AreSameAttribute(attribute, SpecificArgumentsAttribute))
                || ContainsSameAttribute(AdditionalClassArgumentsAttributes, attribute));

        /// <summary>
        /// Records a row that infers this instantiation's type arguments, unless it is already scoped to it.
        /// </summary>
        public void AddRow(AttributeData row, bool isClassRow)
        {
            if (isClassRow)
            {
                if (!IsSpecificClassDataSource(row))
                {
                    (AdditionalClassArgumentsAttributes ??= []).Add(row);
                }
            }
            else if (!IsSpecificMethodDataSource(row))
            {
                (AdditionalArgumentsAttributes ??= []).Add(row);
            }
        }

        private static bool ContainsSameAttribute(List<AttributeData>? attributes, AttributeData attribute)
        {
            if (attributes is null)
            {
                return false;
            }

            foreach (var candidate in attributes)
            {
                if (AreSameAttribute(attribute, candidate))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Method type arguments that break the method's generic constraints, and the rows that inferred them.
    /// </summary>
    /// <param name="Message">The constraint failure, worded as in reflection mode.</param>
    /// <param name="RowSource">The data attribute whose rows inferred the type arguments, if any.</param>
    /// <param name="AllMethodDataSources">The type arguments came from the method's parameters
    /// (<c>IInfersType&lt;T&gt;</c>), so every method data source's rows report the failure.</param>
    private sealed record MethodConstraintViolation(string Message, AttributeData? RowSource, bool AllMethodDataSources)
    {
        /// <summary>
        /// The method-level [GenerateGenericTest] that supplied the type arguments, if any. Reflection mode
        /// reports these failures in the attributes' declaration order (#7222).
        /// </summary>
        public AttributeData? GenerateGenericTest { get; init; }
    }

    /// <summary>
    /// Where the class type arguments of a constraint violation came from. The order matches the
    /// order in which reflection mode discovers them, so both modes report the failures in the same
    /// order (and so with the same test ids).
    /// </summary>
    private enum ClassViolationSource
    {
        GenerateGenericTest = 0,
        ClassArguments = 1,
        MethodArguments = 2,
    }

    /// <summary>
    /// Collects all concrete type instantiations for this generic test method.
    /// </summary>
    private static List<ConcreteInstantiation> CollectConcreteInstantiations(TestMethodMetadata testMethod, string className, out List<string> classConstraintViolations, out bool hadConcreteInstantiations, out bool hadClassTypeArguments)
    {
        var compilation = testMethod.CompilationContext.Compilation;
        var methodName = testMethod.MethodSymbol.Name;
        var results = new List<ConcreteInstantiation>();
        // The violation entry of each concrete class; all of a class's violations share one entry (#7352).
        var violationEntries = new Dictionary<string, ConcreteInstantiation>(StringComparer.Ordinal);
        // A class source can determine its types even when missing method types prevent a full instantiation.
        var classTypeArgumentsInferred = false;
        var processedTypeCombinations = new HashSet<string>();

        // Class type arguments that break the class's constraints, one per row or type (#7107).
        var classViolations = new List<(ClassViolationSource Source, int Order, string Message)>();
        var reportedClassViolations = new HashSet<string>();

        // Instantiations built from a specific data source row, keyed by type combination, so later
        // class or method [Arguments] rows inferring the same types join that instantiation rather
        // than being dropped (#7096, #7106).
        Dictionary<string, ConcreteInstantiation>? rowInstantiations = null;

        // Method data sources of a generic class's non-generic method that infer none of the class's
        // type arguments, such as [Arguments(null)]. They join a method-row instantiation that a
        // [GenerateGenericTest] also lists, since that attribute alone would run every row on it, and
        // every instantiation a class row establishes, since reflection mode runs them there too.
        List<AttributeData>? uninferredMethodDataSources = null;

        // Method data sources whose declared types break the method's constraints while a method-level
        // [GenerateGenericTest] supplies the type arguments. Their rows run on the attribute's types, also
        // when another data source already created that instantiation (#7116). Keyed by the class type
        // arguments: a constraint that names a class type parameter can defer a source on one concrete class
        // but not another, and reflection mode collects the skipped sources per concrete class.
        Dictionary<string, List<AttributeData>>? deferredDataSources = null;

        // A generic method on a non-generic class without [GenerateGenericTest]: every method data source
        // that infers an existing instantiation's types joins it (#7163). With [GenerateGenericTest], a later
        // non-[Arguments] source inferring the same types is dropped, as reflection mode does (#7092).
        var joinsDuplicateMethodSources = testMethod is { IsGenericMethod: true, IsGenericType: false }
            && !HasExplicitGenericTestTypes(testMethod);

        // Without a complete set of constructor-supplied types, method sources supply the class types
        // and partition their rows. Incomplete constructor rows supply values on those instantiations.
        var scopesClassMethodSources = testMethod is { IsGenericType: true, IsGenericMethod: false }
            && !testMethod.TypeSymbol.GetAttributesIncludingBaseTypes().Any(a =>
                a.AttributeClass is { } attributeClass && DataSourceAttributeHelper.IsDataSourceAttribute(attributeClass)
                && !(ClassRowSuppliesNoTypeArguments(testMethod.TypeSymbol, a, testMethod.CompilationContext.Compilation, includePartialRows: true)));

        // Whether every class source that supplies class types declares them at compile time (a literal row, a typed
        // source, or an own-class member whose declared rows infer them). Then method sources join those instantiations
        // and create none of their own, as reflection mode (#7543). A source whose rows only run time reveals is
        // partitioned on every instantiation instead, so method sources still create theirs.
        var classSourcesKnownAtCompileTime = testMethod.IsGenericType && testMethod.TypeSymbol.GetAttributesIncludingBaseTypes().All(a =>
            a.AttributeClass is not { } attributeClass || !DataSourceAttributeHelper.IsDataSourceAttribute(attributeClass)
            || ClassRowSuppliesNoTypeArguments(testMethod.TypeSymbol, a, testMethod.CompilationContext.Compilation, includePartialRows: true)
            || DataSourceAttributeHelper.IsArguments(attributeClass)
            || InferClassTypesFromTypedClassDataSource(testMethod.TypeSymbol, attributeClass, testMethod.CompilationContext.Compilation) is not null
            || IsClassPhaseMemberSource(testMethod, a) && InferClassTypesFromOwnMemberSource(testMethod, a) is not null);

        // A generic class whose widest public constructor takes arguments
        var hasParameterizedConstructor = testMethod.IsGenericType
            && testMethod.TypeSymbol.Constructors
                .Where(c => !c.IsStatic && c.DeclaredAccessibility == Accessibility.Public)
                .OrderByDescending(c => c.Parameters.Length)
                .FirstOrDefault() is { Parameters.Length: > 0 };

        var classTypeArgCount = testMethod.IsGenericType ? testMethod.TypeSymbol.TypeParameters.Length : 0;
        var methodTypeArgCount = testMethod.IsGenericMethod ? testMethod.MethodSymbol.TypeParameters.Length : 0;

        // specificAttr: the row that infers these types (isClassRow says whether it is a class-level
        // [Arguments] row). methodRow: a method-level [Arguments] row paired with a class row when
        // a generic class and a generic method are both inferred from rows. Rows that infer the same
        // valid type arguments share one instantiation, and each still runs (#7096, #7106).
        // reportMethodConstraintViolation: the type arguments were inferred from method-level data,
        // [GenerateGenericTest] or IInfersType<T>. If they break the method's constraints, emit an
        // entry that fails with the same message as reflection mode instead of silently dropping the
        // row (#7097, #7107).
        // reportClassViolationAs: likewise for class type arguments that break the class's
        // constraints; violationSource identifies the row or type, so each one is reported once.
        void TryAddInstantiation(
            ITypeSymbol[] typeArguments,
            AttributeData? specificAttr = null,
            bool reportMethodConstraintViolation = false,
            ClassViolationSource? reportClassViolationAs = null,
            AttributeData? violationSource = null,
            bool isClassRow = false,
            AttributeData? methodRow = null,
            bool fromGenerateGenericTest = false,
            bool deferToGenerateGenericTest = false,
            AttributeData? methodViolationRowSource = null,
            bool methodViolationAllMethodDataSources = false)
        {
            // A generic method of a generic class needs both the class and the method type arguments.
            // A source that supplies only one of them (a method row or [GenerateGenericTest] without a
            // class source) would emit an entry that names the open type parameters, which does not
            // compile (#7117). Those sources are paired with each class source further down instead.
            if (!GenericClassInferencePolicy.IsCompletePair(classTypeArgCount, methodTypeArgCount, typeArguments.Length))
            {
                return;
            }

            var classTypeArgs = classTypeArgCount > 0 ? typeArguments.Take(classTypeArgCount).ToArray() : Array.Empty<ITypeSymbol>();
            var methodTypeArgs = methodTypeArgCount > 0 ? typeArguments.Skip(classTypeArgCount).ToArray() : Array.Empty<ITypeSymbol>();

            // Validate constraints
            if (classTypeArgs.Length > 0 && !ValidateClassTypeConstraints(testMethod.TypeSymbol, classTypeArgs, testMethod.CompilationContext.Compilation))
            {
                // A TestEntry cannot be emitted for a closed type that breaks its own constraints, so
                // the violation is emitted against the open generic type instead.
                if (reportClassViolationAs is { } classViolationSource
                    && (violationSource ?? specificAttr) is { } source
                    && reportedClassViolations.Add(((int)classViolationSource).ToString(CultureInfo.InvariantCulture) + "|" + GetAttributeKey(source)))
                {
                    classViolations.Add((classViolationSource, classViolations.Count, DescribeConstraintViolation(
                        testMethod.TypeSymbol.TypeParameters, classTypeArgs, $"type '{testMethod.TypeSymbol.MetadataName}'", testMethod.CompilationContext.Compilation)));
                }

                return;
            }

            string? methodConstraintViolation = null;
            // Method constraints may name class type parameters (`where U : IEnumerable<T>`), so they
            // are checked with this instantiation's class type arguments substituted in.
            if (methodTypeArgs.Length > 0 && !ValidateTypeConstraints(testMethod.MethodSymbol, methodTypeArgs, testMethod.CompilationContext.Compilation, testMethod.TypeSymbol, classTypeArgs))
            {
                if (!reportMethodConstraintViolation || methodTypeArgs.Length != testMethod.MethodSymbol.TypeParameters.Length)
                {
                    // A source paired with several class sources of one concrete class is deferred once there.
                    // Paired with a class row, the method source is methodRow (specificAttr is the class row).
                    if (deferToGenerateGenericTest && (methodRow ?? specificAttr) is { } deferredSource)
                    {
                        var classKey = BuildTypeKey(classTypeArgs);
                        deferredDataSources ??= new Dictionary<string, List<AttributeData>>();
                        if (!deferredDataSources.TryGetValue(classKey, out var deferredForClass))
                        {
                            deferredDataSources[classKey] = deferredForClass = [];
                        }

                        if (!deferredForClass.Contains(deferredSource))
                        {
                            deferredForClass.Add(deferredSource);
                        }
                    }

                    return;
                }

                methodConstraintViolation = DescribeMethodConstraintViolation(testMethod.MethodSymbol, methodTypeArgs, testMethod.CompilationContext.Compilation, testMethod.TypeSymbol, classTypeArgs);

                // Inferred from the declared type of a [MethodDataSource] member or a typed data source
                // (DataSourceGeneratorAttribute<T> and similar), which a value of a more derived run-time
                // type could satisfy: explain where the type argument came from (#7116).
                if (violationSource is null
                    && specificAttr?.AttributeClass is { } dataSourceClass
                    && (DataSourceAttributeHelper.IsMethodSource(dataSourceClass) || DataSourceAttributeHelper.IsTypedDataSourceAttribute(dataSourceClass))
                    && TryFindConstraintViolation(testMethod.MethodSymbol.TypeParameters, methodTypeArgs, testMethod.CompilationContext.Compilation,
                        out _, out var violatingIndex, testMethod.TypeSymbol, classTypeArgs)
                    && violatingIndex >= 0
                    && !ExactTypeExtensions.IsExactType(methodTypeArgs[violatingIndex]))
                {
                    methodConstraintViolation += DescribeDeclaredTypeInference(testMethod.MethodSymbol.TypeParameters[violatingIndex], methodTypeArgs[violatingIndex]);
                }
            }

            var typeKey = BuildTypeKey(typeArguments);
            if (methodConstraintViolation != null)
            {
                // Each invalid row source is reported once, even when it infers the same types as another.
                var rowSource = violationSource ?? specificAttr;
                typeKey = $"{typeKey}|{(rowSource is null ? "*" : GetAttributeKey(rowSource))}";
            }

            if (!processedTypeCombinations.Add(typeKey))
            {
                if (methodConstraintViolation == null
                    && rowInstantiations is not null
                    && rowInstantiations.TryGetValue(typeKey, out var existing))
                {
                    if (fromGenerateGenericTest && uninferredMethodDataSources is not null && existing.HasMethodRows)
                    {
                        foreach (var uninferred in uninferredMethodDataSources)
                        {
                            existing.AddRow(uninferred, isClassRow: false);
                        }
                    }

                    // The class rows' instantiation of a class-level [GenerateGenericTest]'s types stands for both,
                    // so it also reads the own-class [MethodDataSource] members that only [GenerateGenericTest]
                    // supplies the types of, and those whose declared rows infer these types, whether or not the
                    // method has rows. AddRow skips a source a repeated attribute already added. Reflection mode
                    // does the same in AddDeferredOwnSources and GroupClassRowsByTypeArgumentsAsync (#7208).
                    if (fromGenerateGenericTest && existing.HasClassRows)
                    {
                        foreach (var ownSource in GetOwnClassMethodDataSourcesForInstantiation(testMethod, classTypeArgs))
                        {
                            existing.AddRow(ownSource, isClassRow: true);
                        }
                    }

                    // A generic method on a non-generic class runs only the sources scoped to its
                    // instantiation, so any method data source that infers the same types as an earlier
                    // one (a second [MethodDataSource] declared like the first, say) joins it too.
                    // Inferred sources join matching instantiations for class and method inference.
                    // Instance sources also join when explicit class types close a generic class.
                    // Explicit method types retain reflection mode's duplicate-source behavior.
                    if (specificAttr is not null && GenericMethodInferencePolicy.JoinsDuplicate(
                        isLiteralRow: DataSourceAttributeHelper.IsArguments(specificAttr.AttributeClass),
                        joinsInferredSources: !isClassRow && (joinsDuplicateMethodSources || scopesClassMethodSources
                            || (DataSourceAttributeHelper.IsMethodSource(specificAttr.AttributeClass)
                                && !HasExplicitGenericTestTypes(testMethod)))))
                    {
                        existing.AddRow(specificAttr, isClassRow);
                    }

                    // Literal rows and inferred static or instance sources join the existing class/method pair.
                    // Explicit method types retain reflection mode's duplicate-source behavior.
                    if (methodRow is not null && (DataSourceAttributeHelper.IsArguments(methodRow.AttributeClass)
                        || (DataSourceAttributeHelper.IsMethodSource(methodRow.AttributeClass)
                            && !HasExplicitGenericTestTypes(testMethod))))
                    {
                        existing.AddRow(methodRow, isClassRow: false);
                    }
                }

                return;
            }

            var concreteClassName = GetConcreteClassName(classTypeArgs);

            MethodConstraintViolation? violation = null;
            if (methodConstraintViolation != null)
            {
                violation = new MethodConstraintViolation(
                    methodConstraintViolation,
                    // [GenerateGenericTest] (the violation source) has no rows: it reports one failure.
                    // A method data source paired with a class row reports each of its own rows
                    // (methodViolationRowSource), and IInfersType<T> each row of every method data source.
                    RowSource: methodViolationRowSource ?? (violationSource is null ? specificAttr : null),
                    AllMethodDataSources: methodViolationAllMethodDataSources || (specificAttr is null && violationSource is null))
                {
                    GenerateGenericTest = violationSource,
                };

                // All violations of one concrete class share one entry, so that each failing row gets
                // its own data source index, and so its own test id.
                violationEntries.TryGetValue(concreteClassName, out var existing);
                if (existing != null)
                {
                    existing.MethodConstraintViolations!.Add(violation);
                    return;
                }
            }

            // Build test name. A violation entry is named after the method alone, as in reflection mode.
            string testName;
            if (methodTypeArgs.Length > 0 && violation == null)
            {
                testName = $"{methodName}<{string.Join(", ", methodTypeArgs.Select(t => t.ToTestNameTypeArgument()))}>";
            }
            else
            {
                testName = methodName;
            }

            var instantiation = new ConcreteInstantiation
            {
                ConcreteClassName = concreteClassName,
                TypeArguments = typeArguments,
                ClassTypeArgs = classTypeArgs,
                MethodTypeArgs = methodTypeArgs,
                TestName = testName,
                MethodName = methodName,
                SpecificArgumentsAttribute = specificAttr,
                SpecificIsClassRow = specificAttr is not null && isClassRow,
                HasParameterizedConstructor = hasParameterizedConstructor,
                MethodConstraintViolations = violation == null ? null : [violation],
            };

            results.Add(instantiation);
            if (instantiation.MethodConstraintViolations is not null)
            {
                violationEntries[concreteClassName] = instantiation;
            }

            if (violation == null && specificAttr is not null)
            {
                if (methodRow is not null)
                {
                    instantiation.AddRow(methodRow, isClassRow: false);
                }

                (rowInstantiations ??= new Dictionary<string, ConcreteInstantiation>())[typeKey] = instantiation;
            }
        }

        string GetConcreteClassName(ITypeSymbol[] classTypeArgs)
        {
            if (!testMethod.IsGenericType || classTypeArgs.Length == 0)
            {
                return className;
            }

            var baseClassName = className.Contains("<") ? className.Substring(0, className.IndexOf('<')) : className;
            return $"{baseClassName}<{string.Join(", ", classTypeArgs.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)))}>";
        }

        // A class row combined with a generic method row. A class violation is reported once per
        // class row; a method violation once per method row, as reflection mode reports it when
        // the row's inferred method type arguments fail to resolve.
        // A method data source other than an [Arguments] row (such as [MethodDataSource]) may yield
        // several rows, so a method violation is reported once per row it yields instead.
        // An unreported method violation defers the method source to the method-level [GenerateGenericTest].
        void TryAddCombinedArgumentsInstantiation(ITypeSymbol[] classTypes, ITypeSymbol[] combinedTypes, AttributeData classAttr, AttributeData methodAttr, bool reportMethodConstraintViolation = true)
        {
            TryAddInstantiation(combinedTypes, classAttr,
                reportMethodConstraintViolation: reportMethodConstraintViolation,
                deferToGenerateGenericTest: !reportMethodConstraintViolation,
                reportClassViolationAs: ClassViolationSource.ClassArguments,
                violationSource: ValidateClassTypeConstraints(testMethod.TypeSymbol, classTypes, compilation) ? methodAttr : classAttr,
                isClassRow: true,
                methodRow: methodAttr,
                methodViolationRowSource: DataSourceAttributeHelper.IsArguments(methodAttr.AttributeClass) ? null : methodAttr);
        }

        // A class row paired with method type arguments that no single method data source inferred:
        // a method [GenerateGenericTest] type (methodSource) or IInfersType<T> (null). The class row
        // scopes the entry to itself, and every method data source runs on it, as on a non-generic
        // class (#7117).
        void TryAddClassRowInstantiationWithEveryMethodSource(ITypeSymbol[] classTypes, ITypeSymbol[] combinedTypes, AttributeData classAttr, AttributeData? methodSource, List<AttributeData>? methodDataSources)
        {
            var countBefore = results.Count;
            TryAddInstantiation(combinedTypes, classAttr,
                reportMethodConstraintViolation: true,
                reportClassViolationAs: ClassViolationSource.ClassArguments,
                violationSource: methodSource is not null && ValidateClassTypeConstraints(testMethod.TypeSymbol, classTypes, compilation) ? methodSource : classAttr,
                isClassRow: true,
                methodViolationAllMethodDataSources: methodSource is null);

            if (results.Count > countBefore
                && results[results.Count - 1] is { MethodConstraintViolations: null } added
                && methodDataSources is not null)
            {
                foreach (var dataSource in methodDataSources)
                {
                    added.AddRow(dataSource, isClassRow: false);
                }
            }
        }

        // The class and method type arguments of a generic method of a generic class. A method type
        // argument inferred from a member of the open class (a [MethodDataSource] returning
        // IEnumerable<Func<(T, int)>>) may name a class type parameter, which is replaced by this class
        // type argument, as reflection mode reads the member on the closed class (#7117).
        ITypeSymbol[] CloseOverClass(ITypeSymbol[] classTypes, ITypeSymbol[] methodTypes)
        {
            var combined = GenericClassInferencePolicy.Pair(classTypes, methodTypes);
            for (var i = 0; i < methodTypes.Length; i++)
            {
                combined[classTypes.Length + i] = SubstituteTypeParameters(methodTypes[i], testMethod.TypeSymbol.TypeParameters, classTypes, compilation);
            }

            return combined;
        }

        // A [GenerateGenericTest] instantiation that another data source already created runs only that
        // source's rows, so the deferred sources' rows join it rather than being dropped. Reflection mode
        // does the same in InferMethodInstantiationsFromDataSources (#7116). Only the sources deferred on
        // this instantiation's concrete class join it.
        void JoinDeferredDataSources(ITypeSymbol[] typeArguments)
        {
            if (rowInstantiations is null
                || !rowInstantiations.TryGetValue(BuildTypeKey(typeArguments), out var existing))
            {
                return;
            }

            if (deferredDataSources is not null
                && deferredDataSources.TryGetValue(BuildTypeKey(typeArguments.Take(classTypeArgCount)), out var deferredForClass))
            {
                foreach (var deferred in deferredForClass)
                {
                    existing.AddRow(deferred, isClassRow: false);
                }
            }

            // Instance and derived static sources deliberately skip inference when explicit method
            // types are present. Their rows still join an entry that another source inferred first.
            // This helper is called only for explicit method types.
            foreach (var source in testMethod.MethodAttributes)
            {
                if (DataSourceAttributeHelper.IsMethodSource(source.AttributeClass)
                    && !DataSourceAttributeHelper.IsBuiltIn(source.AttributeClass, "MethodDataSourceAttribute"))
                {
                    existing.AddRow(source, isClassRow: false);
                }
            }
        }

        // Single-pass classification of method attributes into named buckets, replacing the
        // repeated `.Where(...).ToArray()` scans that previously walked MethodAttributes 6-8 times.
        List<AttributeData>? methodArgumentsBucket = null;
        List<AttributeData>? methodDataSourceBucket = null;
        List<AttributeData>? typedDataSourceBucket = null;
        List<AttributeData>? generateGenericTestBucket = null;

        foreach (var attribute in testMethod.MethodAttributes)
        {
            var attributeClass = attribute.AttributeClass;
            if (attributeClass is null)
            {
                continue;
            }

            // Buckets are independent: an attribute may match more than one (e.g.
            // MethodDataSourceAttribute is also an IDataSourceAttribute), matching the original
            // behaviour where each `.Where(...)` scan was evaluated separately.
            if (DataSourceAttributeHelper.IsArguments(attributeClass))
            {
                (methodArgumentsBucket ??= []).Add(attribute);
            }
            else if (DataSourceAttributeHelper.IsMethodSource(attributeClass))
            {
                (methodDataSourceBucket ??= []).Add(attribute);
            }

            if (DataSourceAttributeHelper.IsDataSourceAttribute(attributeClass))
            {
                (typedDataSourceBucket ??= []).Add(attribute);
            }

            if (attributeClass.IsOrInherits("global::TUnit.Core.GenerateGenericTestAttribute"))
            {
                (generateGenericTestBucket ??= []).Add(attribute);
            }
        }

        var methodArgumentsAttributes = methodArgumentsBucket ?? [];

        var classArgumentsAttributes = testMethod.IsGenericType
            ? testMethod.TypeSymbol.GetAttributesIncludingBaseTypes()
                .Where(a => DataSourceAttributeHelper.IsArguments(a.AttributeClass))
                .ToArray()
            : Array.Empty<AttributeData>();

        // Handle class+method Arguments combinations
        if (testMethod is { IsGenericType: true, IsGenericMethod: true } && classArgumentsAttributes.Any() && methodArgumentsAttributes.Any())
        {
            foreach (var classAttr in classArgumentsAttributes)
            {
                var classTypes = InferTypesFromClassArgumentsAttribute(testMethod.TypeSymbol, classAttr, compilation);
                if (classTypes == null || classTypes.Length == 0) continue;

                foreach (var methodAttr in methodArgumentsAttributes)
                {
                    var methodTypes = InferTypesFromArgumentsAttribute(testMethod.MethodSymbol, methodAttr, compilation);
                    if (methodTypes == null || methodTypes.Length == 0) continue;

                    var combinedTypes = new ITypeSymbol[classTypes.Length + methodTypes.Length];
                    Array.Copy(classTypes, 0, combinedTypes, 0, classTypes.Length);
                    Array.Copy(methodTypes, 0, combinedTypes, classTypes.Length, methodTypes.Length);
                    TryAddCombinedArgumentsInstantiation(classTypes, combinedTypes, classAttr, methodAttr);
                }
            }
        }
        else
        {
            // Handle class-only or method-only Arguments attributes
            var allArgumentsAttributes = new List<AttributeData>();
            if (!(testMethod is { IsGenericType: true, IsGenericMethod: false }))
            {
                allArgumentsAttributes.AddRange(methodArgumentsAttributes);
            }
            allArgumentsAttributes.AddRange(classArgumentsAttributes);

            foreach (var argAttr in allArgumentsAttributes)
            {
                ITypeSymbol[]? inferredTypes;
                var isClassArgumentsAttribute = testMethod.IsGenericType && classArgumentsAttributes.Contains(argAttr);
                if (isClassArgumentsAttribute)
                {
                    inferredTypes = InferTypesFromClassArgumentsAttribute(testMethod.TypeSymbol, argAttr, compilation);
                }
                else
                {
                    inferredTypes = InferTypesFromArgumentsAttribute(testMethod.MethodSymbol, argAttr, compilation);
                }
                if (inferredTypes is { Length: > 0 })
                {
                    // Several rows may infer the same types (e.g. [Arguments(1)] [Arguments(2)]) and
                    // each must still run, so later rows join the first row's instantiation.
                    TryAddInstantiation(inferredTypes, argAttr,
                        reportMethodConstraintViolation: !isClassArgumentsAttribute,
                        reportClassViolationAs: isClassArgumentsAttribute ? ClassViolationSource.ClassArguments : null,
                        isClassRow: isClassArgumentsAttribute);
                }
            }
        }

        // Method-level [Arguments] rows of a non-generic method that infer the generic class's type arguments
        List<AttributeData>? inferringRows = null;

        // Handle generic classes with non-generic methods that have method-level Arguments
        if (testMethod is { IsGenericType: true, IsGenericMethod: false } && methodArgumentsAttributes.Count > 0)
        {
            // When [GenerateGenericTest] or a class-level data source already supplies the class type
            // arguments, a method row's values need not infer them: [GenerateGenericTest(typeof(object))]
            // with [Arguments(1)] runs C<object>, so the C<int> inferred here is not reported as a
            // violation. A class row whose values go to no type parameter supplies none (#7209), so beside
            // it an [Arguments(null)] row still infers object, as without a class row, and a method row
            // that infers types breaking the class's constraints is reported. Reflection mode applies the
            // same rule.
            // Explicit generic tests are not inherited; constructor data sources are.
            var classTypeArgumentsSupplied = testMethod.TypeSymbol.GetAttributes().Any(a =>
                a.AttributeClass?.IsOrInherits("global::TUnit.Core.GenerateGenericTestAttribute") is true)
                || testMethod.TypeSymbol.GetAttributesIncludingBaseTypes().Any(a =>
                    a.AttributeClass is { } attributeClass
                    && DataSourceAttributeHelper.IsDataSourceAttribute(attributeClass)
                    && !(ClassRowSuppliesNoTypeArguments(testMethod.TypeSymbol, a, testMethod.CompilationContext.Compilation, includePartialRows: true)));

            // classTypeArgumentsSupplied already includes explicit [GenerateGenericTest] class types.
            foreach (var methodArgAttr in methodArgumentsAttributes)
            {
                var inferredTypes = InferClassTypesFromMethodArguments(testMethod.TypeSymbol, testMethod.MethodSymbol, methodArgAttr, compilation,
                    nullArgumentsArrayInfersObject: GenericClassInferencePolicy.NullMethodRowInfersObject(classTypeArgumentsSupplied, hasExplicitClassTypes: false));
                if (inferredTypes is { Length: > 0 })
                {
                    (inferringRows ??= []).Add(methodArgAttr);
                    TryAddInstantiation(inferredTypes, methodArgAttr,
                        reportClassViolationAs: classTypeArgumentsSupplied ? null : ClassViolationSource.MethodArguments);
                }
            }

            foreach (var dataSourceAttr in typedDataSourceBucket ?? Enumerable.Empty<AttributeData>())
            {
                if (inferringRows is null || !inferringRows.Contains(dataSourceAttr))
                {
                    (uninferredMethodDataSources ??= []).Add(dataSourceAttr);
                }
            }
        }

        // With a method-level [GenerateGenericTest], a data source whose declared type breaks the method's
        // constraints is not reported: its rows run on the attribute's type arguments instead, which is how
        // a data source declared with a broad type (object, an interface or int?) supplies more specific
        // values. Reflection mode skips such sources the same way (InferMethodInstantiationsFromDataSources
        // in TUnit.Engine), and TUnit0001 accepts them (#7116).
        // Empty or wrongly sized explicit types fail independently (#7222), so declared sources
        // still defer to them, matching reflection discovery and preserving the existing behavior.
        var hasExplicitMethodTypes = testMethod.IsGenericMethod && generateGenericTestBucket is not null;
        // Arguments are collected above; explicit types are paired below. Both adapters use
        // the shared table to order the declared sources between these boundary phases.
        foreach (var rule in GenericMethodInferencePolicy.Rules)
        {
            var reportDataSourceConstraintViolations = GenericMethodInferencePolicy.ReportsConstraintViolation(rule.Source, hasExplicitMethodTypes);
            switch (rule.Source)
            {
                case GenericMethodInferencePolicy.Source.TypedDataSource:
                    // Class sources that supply complete class types keep a non-generic method's typed sources on their
                    // instantiations, creating none of their own, as for member sources and reflection mode (#7543).
                    if (testMethod is { IsGenericType: true, IsGenericMethod: false } && !scopesClassMethodSources && classSourcesKnownAtCompileTime)
                    {
                        break;
                    }

                    // A typed source on a non-generic method that closes the class reports class types breaking the class's
                    // constraints, as reflection mode does, unless explicit class types are given (#7904 review).
                    var reportTypedClassViolation = testMethod is { IsGenericType: true, IsGenericMethod: false } && scopesClassMethodSources
                        && !testMethod.TypeSymbol.GetAttributes().Any(a => a.AttributeClass?.IsOrInherits("global::TUnit.Core.GenerateGenericTestAttribute") is true);
                    foreach (var dataSourceAttr in typedDataSourceBucket ?? Enumerable.Empty<AttributeData>())
                    {
                        var inferredTypes = InferTypesFromDataSourceAttribute(testMethod.MethodSymbol, dataSourceAttr);
                        if (inferredTypes is { Length: > 0 })
                        {
                            TryAddInstantiation(inferredTypes, rule.ScopesRows ? dataSourceAttr : null, reportMethodConstraintViolation: reportDataSourceConstraintViolations,
                                reportClassViolationAs: reportTypedClassViolation ? ClassViolationSource.MethodArguments : null,
                                violationSource: reportTypedClassViolation ? dataSourceAttr : null,
                                deferToGenerateGenericTest: !reportDataSourceConstraintViolations);
                        }
                    }
                    break;
                case GenericMethodInferencePolicy.Source.ParameterAttribute:
                    if (testMethod.IsGenericMethod)
                    {
                        var inferredTypes = InferTypesFromTypeInferringAttributes(testMethod.MethodSymbol);
                        if (inferredTypes is { Length: > 0 })
                        {
                            TryAddInstantiation(inferredTypes, reportMethodConstraintViolation: true);
                        }
                    }
                    break;
                case GenericMethodInferencePolicy.Source.MethodDataSource:
                    if (testMethod.IsGenericMethod)
                    {
                        foreach (var mdsAttr in methodDataSourceBucket ?? Enumerable.Empty<AttributeData>())
                        {
                            var inferredTypes = InferTypesFromMethodDataSource(testMethod, mdsAttr);
                            if (inferredTypes is { Length: > 0 })
                            {
                                TryAddInstantiation(inferredTypes, rule.ScopesRows ? mdsAttr : null, reportMethodConstraintViolation: reportDataSourceConstraintViolations,
                                    deferToGenerateGenericTest: !reportDataSourceConstraintViolations);
                            }
                        }
                    }
                    break;
            }
        }

        // Class-only sources have their own precedence: member sources precede parameter inference.
        if (testMethod is { IsGenericType: true, IsGenericMethod: false })
        {
            foreach (var mdsAttr in methodDataSourceBucket ?? Enumerable.Empty<AttributeData>())
            {
                if (!scopesClassMethodSources && !classSourcesKnownAtCompileTime
                    && InferClassTypesFromMethodDataSource(testMethod, mdsAttr) is { Length: > 0 } runtimeClassInferredTypes)
                {
                    // Class sources whose rows only run time reveals are partitioned on each instantiation, so a method
                    // source's declared rows still create one; the source also joins the class sources' instantiations.
                    TryAddInstantiation(runtimeClassInferredTypes);
                    (uninferredMethodDataSources ??= []).Add(mdsAttr);
                }
                else if (scopesClassMethodSources && InferClassTypesFromMethodDataSource(testMethod, mdsAttr) is { Length: > 0 } inferredTypes)
                {
                    // As in reflection discovery, each source belongs to the class types its row infers.
                    // Sources inferring the same types join the existing instantiation.
                    // Types breaking the class's constraints are reported, as for a literal row, unless explicit class
                    // types are given; reflection mode reports them the same way (#7885).
                    TryAddInstantiation(inferredTypes, mdsAttr,
                        reportClassViolationAs: testMethod.TypeSymbol.GetAttributes().Any(a => a.AttributeClass?.IsOrInherits("global::TUnit.Core.GenerateGenericTestAttribute") is true)
                            ? null
                            : ClassViolationSource.MethodArguments);
                    uninferredMethodDataSources?.Remove(mdsAttr);
                }
                else if (!scopesClassMethodSources)
                {
                    // Constructor-supplied types keep every method source, including one whose declared rows infer
                    // the same class or another one: they join the constructor's instantiations and create none of
                    // their own, as reflection mode reads them (#7543).
                    (uninferredMethodDataSources ??= []).Add(mdsAttr);
                }
                else
                {
                    // Explicit or constructor-supplied class types also run sources whose declared
                    // rows cannot infer the class, including instance and external sources.
                    (uninferredMethodDataSources ??= []).Add(mdsAttr);
                }
            }

            // Sources without declared row types still run on explicitly supplied class types,
            // and beside constructor rows that provide values without inferring class types.
            foreach (var source in typedDataSourceBucket ?? Enumerable.Empty<AttributeData>())
            {
                // Instance sources keep their existing fallback behavior even though they inherit MethodDataSourceAttribute.
                if (!DataSourceAttributeHelper.IsArguments(source.AttributeClass)
                    && (!DataSourceAttributeHelper.IsOrInheritsBuiltIn(source.AttributeClass, "MethodDataSourceAttribute")
                        || DataSourceAttributeHelper.IsOrInheritsBuiltIn(source.AttributeClass, "InstanceMethodDataSourceAttribute"))
                    && (uninferredMethodDataSources is null || !uninferredMethodDataSources.Contains(source)))
                {
                    (uninferredMethodDataSources ??= []).Add(source);
                }
            }

            if (InferTypesFromTypedDataSourceForClass(testMethod.TypeSymbol, testMethod.MethodSymbol) is { Length: > 0 } parameterTypes)
            {
                TryAddInstantiation(parameterTypes);
            }
        }

        // Process class-level Arguments attributes for generic classes
        if (testMethod.IsGenericType)
        {
            foreach (var argAttr in classArgumentsAttributes)
            {
                var classInferredTypes = InferTypesFromClassArgumentsAttribute(testMethod.TypeSymbol, argAttr, compilation);
                if (classInferredTypes is { Length: > 0 })
                {
                    classTypeArgumentsInferred |= ValidateClassTypeConstraints(testMethod.TypeSymbol, classInferredTypes, compilation);
                    if (testMethod.IsGenericMethod)
                    {
                        foreach (var methodArgAttr in methodArgumentsAttributes)
                        {
                            var methodInferredTypes = InferTypesFromArgumentsAttribute(testMethod.MethodSymbol, methodArgAttr, compilation);
                            if (methodInferredTypes is { Length: > 0 })
                            {
                                TryAddCombinedArgumentsInstantiation(classInferredTypes, GenericClassInferencePolicy.Pair(classInferredTypes, methodInferredTypes), argAttr, methodArgAttr);
                            }
                        }
                    }
                    else
                    {
                        TryAddInstantiation(classInferredTypes, argAttr, reportClassViolationAs: ClassViolationSource.ClassArguments, isClassRow: true);
                    }
                }
            }

            // An own-class [MethodDataSource] member whose declared rows infer the class types through the constructor
            // they bind to closes the class on its own, as reflection mode closes it at discovery (#7333, #7446):
            // IEnumerable<(int[], int)> Rows() on C<T>(T[] values, int id) runs on C<int>. Members inferring an existing
            // [Arguments] row's instantiation join it later, through GetOwnClassMethodDataSourcesForInstantiation.
            if (!testMethod.IsGenericMethod)
            {
                // Inherited own-class members included, as reflection mode's ExtractDataSources reads them (#7543). An
                // inherited typeof(Provider) source is partitioned by its rows' values instead, as reflection reads it.
                foreach (var attribute in testMethod.TypeSymbol.GetAttributesIncludingBaseTypes())
                {
                    if (!IsClassPhaseMemberSource(testMethod, attribute))
                    {
                        continue;
                    }

                    if (InferClassTypesFromOwnMemberSource(testMethod, attribute) is not { Length: > 0 } memberClassTypes)
                    {
                        continue;
                    }

                    if (results.Any(r => r.ClassTypeArgs.Length > 0 && InferredTypesMatch(r.ClassTypeArgs, memberClassTypes))
                        || rowInstantiations?.Values.Any(r => r.ClassTypeArgs.Length > 0 && InferredTypesMatch(r.ClassTypeArgs, memberClassTypes)) == true)
                    {
                        continue;
                    }

                    classTypeArgumentsInferred |= ValidateClassTypeConstraints(testMethod.TypeSymbol, memberClassTypes, compilation);
                    TryAddInstantiation(memberClassTypes, attribute, reportClassViolationAs: ClassViolationSource.ClassArguments, isClassRow: true);
                }

                // A typed class source (DataSourceGeneratorAttribute<string, int>), declared or inherited, closes the class
                // through the constructor its declared types bind to, as reflection mode closes it at discovery (#7543):
                // ("source", 42) on C<T>(object first, T second) runs on C<int>. One inferring an instantiation another
                // row already made joins it below (#7335).
                foreach (var attribute in testMethod.TypeSymbol.GetAttributesIncludingBaseTypes())
                {
                    if (attribute.AttributeClass is not { } attributeClass
                        || !DataSourceAttributeHelper.IsTypedDataSourceAttribute(attributeClass)
                        || InferClassTypesFromTypedClassDataSource(testMethod.TypeSymbol, attributeClass, compilation) is not { Length: > 0 } typedClassTypes
                        || results.Any(r => r.ClassTypeArgs.Length > 0 && InferredTypesMatch(r.ClassTypeArgs, typedClassTypes))
                        || rowInstantiations?.Values.Any(r => r.ClassTypeArgs.Length > 0 && InferredTypesMatch(r.ClassTypeArgs, typedClassTypes)) == true)
                    {
                        continue;
                    }

                    classTypeArgumentsInferred |= ValidateClassTypeConstraints(testMethod.TypeSymbol, typedClassTypes, compilation);
                    TryAddInstantiation(typedClassTypes, attribute, reportClassViolationAs: ClassViolationSource.ClassArguments, isClassRow: true);
                }
            }
        }

        // Adds a failure to the concrete class's violation entry, creating that entry when it has none. All
        // violations of one concrete class share one entry, so each gets its own data source index and test id.
        void AddMethodViolation(string concreteClassName, ITypeSymbol[] concreteClassTypeArgs, MethodConstraintViolation violation, AttributeData? specificMethodSource = null)
        {
            violationEntries.TryGetValue(concreteClassName, out var existing);
            if (existing != null)
            {
                existing.MethodConstraintViolations!.Add(violation);
                return;
            }

            var entry = new ConcreteInstantiation
            {
                ConcreteClassName = concreteClassName,
                TypeArguments = concreteClassTypeArgs,
                ClassTypeArgs = concreteClassTypeArgs,
                MethodTypeArgs = [],
                TestName = methodName,
                MethodName = methodName,
                HasParameterizedConstructor = hasParameterizedConstructor,
                MethodConstraintViolations = [violation],
                SpecificArgumentsAttribute = specificMethodSource,
            };
            results.Add(entry);
            violationEntries[concreteClassName] = entry;
        }

        // Process GenerateGenericTest attributes
        // GenerateGenericTestAttribute takes params Type[] in its constructor, so extract from constructor args
        {
            // A wrongly sized one, or one naming a null or pointer type, fails on its own further down instead (#7222)
            var methodGenericTestAttrs = testMethod.IsGenericMethod && generateGenericTestBucket is not null
                ? generateGenericTestBucket
                    .Where(a => DescribeGenerateGenericTestArityError(methodName, ExtractDeclaredTypeArgsFromGenerateGenericTestAttribute(a), methodTypeArgCount) is null)
                    .Select(a => (Attribute: a, TypeArgs: ExtractTypeArgsFromGenerateGenericTestAttribute(a)))
                    .ToList()
                : [];

            var classGenericTestAttrs = testMethod.IsGenericType
                ? testMethod.TypeSymbol.GetAttributes()
                    .Where(a => a.AttributeClass?.IsOrInherits("global::TUnit.Core.GenerateGenericTestAttribute") is true)
                    .Select(a => (Attribute: a, TypeArgs: ExtractTypeArgsFromGenerateGenericTestAttribute(a)))
                    .Where(t => t.TypeArgs is { Length: > 0 })
                    .ToList()
                : [];

            classTypeArgumentsInferred |= classGenericTestAttrs.Any(t =>
                t.TypeArgs!.Length == classTypeArgCount && ValidateClassTypeConstraints(testMethod.TypeSymbol, t.TypeArgs, compilation));

            if (testMethod is { IsGenericType: true, IsGenericMethod: true })
            {
                // A generic method of a generic class pairs every class source with every method
                // source (#7117), as reflection mode closes the method on each concrete class. Method
                // data sources come first, in reflection mode's order, so a type that one of them
                // infers runs only that source. Any other [GenerateGenericTest] type runs every method
                // data source. A null source (IInfersType<T>) also runs every method data source.
                var methodSources = new List<(ITypeSymbol[]? Types, AttributeData? Source, GenericMethodInferencePolicy.Source PolicySource)>();
                foreach (var rule in GenericMethodInferencePolicy.Rules)
                {
                    switch (rule.Source)
                    {
                        case GenericMethodInferencePolicy.Source.Arguments:
                            foreach (var methodArgAttr in methodArgumentsAttributes)
                            {
                                AddMethodSource(InferTypesFromArgumentsAttribute(testMethod.MethodSymbol, methodArgAttr, compilation), methodArgAttr, rule);
                            }
                            break;
                        case GenericMethodInferencePolicy.Source.TypedDataSource:
                            foreach (var dataSourceAttr in typedDataSourceBucket ?? Enumerable.Empty<AttributeData>())
                            {
                                AddMethodSource(InferTypesFromDataSourceAttribute(testMethod.MethodSymbol, dataSourceAttr), dataSourceAttr, rule);
                            }
                            break;
                        case GenericMethodInferencePolicy.Source.ParameterAttribute:
                            AddMethodSource(InferTypesFromTypeInferringAttributes(testMethod.MethodSymbol), null, rule);
                            break;
                        case GenericMethodInferencePolicy.Source.MethodDataSource:
                            foreach (var mdsAttr in methodDataSourceBucket ?? Enumerable.Empty<AttributeData>())
                            {
                                AddMethodSource(InferTypesFromMethodDataSource(testMethod, mdsAttr), mdsAttr, rule);
                            }
                            break;
                    }
                }

                void AddMethodSource(ITypeSymbol[]? types, AttributeData? source, GenericMethodInferencePolicy.Rule rule)
                {
                    // A source that closes both class and method is already a full instantiation,
                    // rather than a method source to pair once more with every class source.
                    // Method data sources can require concrete class arguments before inference
                    // succeeds (for example TClass feeding T?). Retain them for the closed-class retry.
                    if ((types is not null && types.Length == methodTypeArgCount)
                        || (types is null && source is not null && rule.Source == GenericMethodInferencePolicy.Source.MethodDataSource))
                    {
                        methodSources.Add((types, rule.ScopesRows ? source : null, rule.Source));
                    }
                }

                var uninferredClassSources = new List<(ITypeSymbol[] ClassTypes, AttributeData? Source, AttributeData? ClassRow)>();

                // A retry that still cannot infer method types must report its rows on this closed
                // class. Keep its constructor row, so another class pairing cannot duplicate the failure.
                void ReportUninferredClassSource(ITypeSymbol[] classTypes, AttributeData? source, AttributeData? classRow = null)
                {
                    if (hasExplicitMethodTypes || source is null
                        || !ValidateClassTypeConstraints(testMethod.TypeSymbol, classTypes, compilation)) return;
                    var concreteClassName = GetConcreteClassName(classTypes);
                    // Parameter attributes may have already inferred a method that runs this source.
                    // Check after all pairings so source declaration order cannot add a false failure.
                    if (results.Any(result => result.ConcreteClassName == concreteClassName
                        && result.MethodConstraintViolations is null
                        && (result.SpecificArgumentsAttribute is null || result.IsSpecificMethodDataSource(source)))) return;
                    var existing = results.FirstOrDefault(result => result.ConcreteClassName == concreteClassName
                        && result.MethodConstraintViolations is not null);
                    if (existing?.MethodConstraintViolations?.Any(violation => violation.RowSource is { } row && AreSameAttribute(row, source)) is not true)
                    {
                        AddMethodViolation(concreteClassName, classTypes, CreateUninferredTypeArgumentFailure(methodName, source), source);
                    }
                    if (classRow is not null)
                    {
                        results.First(result => result.ConcreteClassName == concreteClassName
                            && result.MethodConstraintViolations is not null).AddRow(classRow, isClassRow: true);
                    }
                }

                // With a method-level [GenerateGenericTest], a typed data source or [MethodDataSource] whose
                // declared type breaks the method's constraints is not reported, as on a non-generic class
                // and as reflection mode skips it on each concrete class.
                foreach (var classGenericTest in classGenericTestAttrs)
                {
                    var classIsValid = ValidateClassTypeConstraints(testMethod.TypeSymbol, classGenericTest.TypeArgs!, compilation);
                    foreach (var (methodTypes, source, policySource) in methodSources)
                    {
                        var reportsViolation = GenericMethodInferencePolicy.ReportsConstraintViolation(policySource, hasExplicitMethodTypes);
                        var concreteMethodTypes = policySource == GenericMethodInferencePolicy.Source.MethodDataSource && source is not null
                            ? InferTypesFromMethodDataSource(testMethod, source, classGenericTest.TypeArgs!)
                            : methodTypes;
                        if (concreteMethodTypes is null)
                        {
                            uninferredClassSources.Add((classGenericTest.TypeArgs!, source, null));
                            continue;
                        }
                        TryAddInstantiation(CloseOverClass(classGenericTest.TypeArgs!, concreteMethodTypes), source,
                            reportMethodConstraintViolation: reportsViolation,
                            deferToGenerateGenericTest: !reportsViolation,
                            reportClassViolationAs: ClassViolationSource.GenerateGenericTest,
                            violationSource: classIsValid ? null : classGenericTest.Attribute);
                    }
                }

                // Class rows: literal [Arguments] rows, and class-level [MethodDataSource] members whose declared rows
                // infer the class types, so a generic method gets the classes reflection mode infers from them (#7369).
                var classRowCandidates = classArgumentsAttributes
                    .Select(attribute => (Attribute: attribute, Types: InferTypesFromClassArgumentsAttribute(testMethod.TypeSymbol, attribute, compilation)))
                    .Concat(testMethod.TypeSymbol.GetAttributes()
                        .Select(attribute => (Attribute: attribute, Types: InferClassTypesFromOwnMemberSource(testMethod, attribute))))
                    .ToArray();
                foreach (var (classAttr, classTypes) in classRowCandidates)
                {
                    if (classTypes is not { Length: > 0 })
                    {
                        continue;
                    }

                    // Method rows were already paired with this class row above; they join their entries.
                    foreach (var (methodTypes, source, policySource) in methodSources)
                    {
                        var concreteMethodTypes = policySource == GenericMethodInferencePolicy.Source.MethodDataSource && source is not null
                            ? InferTypesFromMethodDataSource(testMethod, source, classTypes)
                            : methodTypes;
                        if (concreteMethodTypes is null)
                        {
                            uninferredClassSources.Add((classTypes, source, classAttr));
                            continue;
                        }
                        if (source is not null)
                        {
                            TryAddCombinedArgumentsInstantiation(classTypes, CloseOverClass(classTypes, concreteMethodTypes), classAttr, source,
                                reportMethodConstraintViolation: GenericMethodInferencePolicy.ReportsConstraintViolation(policySource, hasExplicitMethodTypes));
                        }
                        else
                        {
                            TryAddClassRowInstantiationWithEveryMethodSource(classTypes, CloseOverClass(classTypes, concreteMethodTypes), classAttr, methodSource: null, typedDataSourceBucket);
                        }
                    }

                    foreach (var methodGenericTest in methodGenericTestAttrs)
                    {
                        var combined = GenericClassInferencePolicy.Pair(classTypes, methodGenericTest.TypeArgs!);
                        TryAddClassRowInstantiationWithEveryMethodSource(classTypes, combined, classAttr, methodGenericTest.Attribute, typedDataSourceBucket);

                        // After the add, so the deferred sources also join an entry that a method row created
                        // earlier, which the add above leaves unchanged
                        JoinDeferredDataSources(combined);
                    }
                }

                // Cartesian product of class and method type args
                foreach (var classGenericTest in classGenericTestAttrs)
                {
                    foreach (var methodGenericTest in methodGenericTestAttrs)
                    {
                        var combined = GenericClassInferencePolicy.Pair(classGenericTest.TypeArgs!, methodGenericTest.TypeArgs!);
                        JoinDeferredDataSources(combined);
                        TryAddInstantiation(combined,
                            reportMethodConstraintViolation: true,
                            reportClassViolationAs: ClassViolationSource.GenerateGenericTest,
                            violationSource: ValidateClassTypeConstraints(testMethod.TypeSymbol, classGenericTest.TypeArgs!, testMethod.CompilationContext.Compilation)
                                ? methodGenericTest.Attribute
                                : classGenericTest.Attribute);
                    }
                }
                foreach (var (classTypes, source, classRow) in uninferredClassSources)
                {
                    ReportUninferredClassSource(classTypes, source, classRow);
                }
            }
            else
            {
                // Only class or only method
                foreach (var classGenericTest in classGenericTestAttrs)
                {
                    TryAddInstantiation(classGenericTest.TypeArgs!,
                        reportClassViolationAs: ClassViolationSource.GenerateGenericTest,
                        violationSource: classGenericTest.Attribute,
                        fromGenerateGenericTest: true);
                }
                // Declaration order, with each wrongly sized one failing where it stands, as reflection mode
                // reports them (#7222)
                foreach (var attribute in testMethod.IsGenericMethod ? generateGenericTestBucket ?? [] : [])
                {
                    if (DescribeGenerateGenericTestArityError(methodName, ExtractDeclaredTypeArgsFromGenerateGenericTestAttribute(attribute), methodTypeArgCount) is { } arityError)
                    {
                        AddMethodViolation(className, [], new MethodConstraintViolation(arityError, RowSource: null, AllMethodDataSources: false)
                        {
                            GenerateGenericTest = attribute,
                        });
                        continue;
                    }

                    var typeArgs = ExtractTypeArgsFromGenerateGenericTestAttribute(attribute)!;
                    JoinDeferredDataSources(typeArgs);
                    TryAddInstantiation(typeArgs,
                        reportMethodConstraintViolation: true,
                        violationSource: attribute);
                }
            }

            // A generic method of a generic class: reflection mode resolves the method on each concrete class,
            // so a wrongly sized [GenerateGenericTest] fails once on each of them (#7222). That includes a
            // concrete class on which no [GenerateGenericTest] is valid, so no instantiation names it.
            if (testMethod is { IsGenericType: true, IsGenericMethod: true } && generateGenericTestBucket is not null)
            {
                List<(AttributeData Attribute, string Message)>? arityErrors = null;
                foreach (var attribute in generateGenericTestBucket)
                {
                    if (DescribeGenerateGenericTestArityError(methodName, ExtractDeclaredTypeArgsFromGenerateGenericTestAttribute(attribute), methodTypeArgCount) is { } arityError)
                    {
                        (arityErrors ??= []).Add((attribute, arityError));
                    }
                }

                if (arityErrors is not null)
                {
                    var concreteClasses = new List<(string Name, ITypeSymbol[] ClassTypeArgs)>();
                    var seenConcreteClasses = new HashSet<string>();
                    foreach (var result in results)
                    {
                        AddConcreteClass(result.ClassTypeArgs);
                    }

                    foreach (var classGenericTest in classGenericTestAttrs)
                    {
                        AddConcreteClass(classGenericTest.TypeArgs!);
                    }

                    // The same class rows the pairing above reads: [Arguments] rows and class-level member sources (#7352).
                    foreach (var classAttr in classArgumentsAttributes)
                    {
                        if (InferTypesFromClassArgumentsAttribute(testMethod.TypeSymbol, classAttr, compilation) is { } classTypes)
                        {
                            AddConcreteClass(classTypes);
                        }
                    }

                    foreach (var attribute in testMethod.TypeSymbol.GetAttributes())
                    {
                        if (InferClassTypesFromOwnMemberSource(testMethod, attribute) is { Length: > 0 } memberClassTypes)
                        {
                            AddConcreteClass(memberClassTypes);
                        }
                    }

                    foreach (var (concreteClassName, concreteClassTypeArgs) in concreteClasses)
                    {
                        foreach (var (attribute, arityError) in arityErrors)
                        {
                            AddMethodViolation(concreteClassName, concreteClassTypeArgs, new MethodConstraintViolation(arityError, RowSource: null, AllMethodDataSources: false)
                            {
                                GenerateGenericTest = attribute,
                            });
                        }

                        // The constraint failures of correctly sized ones were added first. Put every
                        // [GenerateGenericTest] failure in declaration order, as reflection mode reports them.
                        if (violationEntries.TryGetValue(concreteClassName, out var violationEntry) && violationEntry.MethodConstraintViolations is { } violations)
                        {
                            SortByGenerateGenericTestOrder(violations, generateGenericTestBucket);
                        }
                    }

                    void AddConcreteClass(ITypeSymbol[] classTypeArgs)
                    {
                        if (classTypeArgs.Length == classTypeArgCount
                            && ValidateClassTypeConstraints(testMethod.TypeSymbol, classTypeArgs, compilation)
                            && seenConcreteClasses.Add(GetConcreteClassName(classTypeArgs)))
                        {
                            concreteClasses.Add((GetConcreteClassName(classTypeArgs), classTypeArgs));
                        }
                    }
                }
            }
        }

        // A class row fixes the instantiation's types on its own, so an own-class [MethodDataSource] member whose
        // declared rows infer the same types supplies further class rows for it, with or without [GenerateGenericTest],
        // as reflection mode groups those rows with the class [Arguments] rows (#7208). A member whose rows infer no
        // types needs [GenerateGenericTest] to close the class it is read on, so only that path adds it.
        if (testMethod.IsGenericType && rowInstantiations is not null)
        {
            foreach (var instantiation in rowInstantiations.Values)
            {
                if (instantiation.HasClassRows)
                {
                    // Typed class sources sharing these types contribute rows even when an
                    // [Arguments] row already established the instantiation (#7335).
                    foreach (var attribute in testMethod.TypeSymbol.GetAttributesIncludingBaseTypes())
                    {
                        if (attribute.AttributeClass is { } attributeClass
                            && DataSourceAttributeHelper.IsTypedDataSourceAttribute(attributeClass)
                            && InferClassTypesFromTypedClassDataSource(testMethod.TypeSymbol, attributeClass, compilation) is { } classTypes
                            && InferredTypesMatch(classTypes, instantiation.ClassTypeArgs))
                        {
                            instantiation.AddRow(attribute, isClassRow: true);
                        }
                    }

                    foreach (var ownSource in GetOwnClassMethodDataSourcesForInstantiation(testMethod, instantiation.ClassTypeArgs, includeUninferred: false))
                    {
                        instantiation.AddRow(ownSource, isClassRow: true);
                    }
                }
            }
        }

        // A class row fixes the instantiation's types on its own, so method rows that infer no type
        // apply to it as they do to any other test of that class. Without them, a method whose
        // parameters use the class's type arguments would get no method data source at all.
        if (uninferredMethodDataSources is not null && rowInstantiations is not null && MethodParametersReferenceTypeParameters(testMethod))
        {
            foreach (var instantiation in rowInstantiations.Values)
            {
                if (instantiation.HasClassRows)
                {
                    foreach (var uninferred in uninferredMethodDataSources)
                    {
                        instantiation.AddRow(uninferred, isClassRow: false);
                    }
                }
            }
        }

        // Without a class data source that supplies class types (none, or only type-free ones such as an external source for
        // C<T>(int number)), a method source whose declared rows infer no class types (IEnumerable<object>) joins each
        // instantiation the method's own rows infer, as reflection mode runs it there, instead of running on none (#7362).
        // Its rows are converted on that instantiation like any other method row.
        if (uninferredMethodDataSources is not null && rowInstantiations is not null
            && testMethod is { IsGenericType: true, IsGenericMethod: false }
            && testMethod.TypeSymbol.GetAttributesIncludingBaseTypes().All(a => a.AttributeClass is not { } attributeClass
                || !DataSourceAttributeHelper.IsDataSourceAttribute(attributeClass)
                || !DataSourceAttributeHelper.IsArguments(attributeClass)
                    && ClassRowSuppliesNoTypeArguments(testMethod.TypeSymbol, a, testMethod.CompilationContext.Compilation, includePartialRows: true))
            && MethodParametersReferenceTypeParameters(testMethod))
        {
            foreach (var instantiation in rowInstantiations.Values)
            {
                if (instantiation is { HasMethodRows: true, HasClassRows: false })
                {
                    foreach (var uninferred in uninferredMethodDataSources)
                    {
                        if (DataSourceAttributeHelper.IsOrInheritsBuiltIn(uninferred.AttributeClass, "MethodDataSourceAttribute"))
                        {
                            instantiation.AddRow(uninferred, isClassRow: false);
                        }
                    }
                }
            }
        }

        var removedWithoutMethodRows = false;
        // When every data source of a non-generic method is a literal row that infers its own class instantiation, an
        // instantiation none of them infers (a class row's or a [GenerateGenericTest]'s) has no method row to run, so it
        // yields no test, as reflection mode skips it, instead of one invoked without arguments (#7543).
        if (testMethod is { IsGenericType: true, IsGenericMethod: false } && inferringRows is { Count: > 0 }
            && testMethod.MethodAttributes.All(a => a.AttributeClass is not { } attributeClass
                || !DataSourceAttributeHelper.IsDataSourceAttribute(attributeClass)
                || inferringRows.Any(row => AreSameAttribute(row, a))))
        {
            // An explicit instantiation without class rows still runs every method row, as reflection mode runs it.
            removedWithoutMethodRows = results.RemoveAll(instantiation => instantiation is { HasClassRows: true, HasMethodRows: false, MethodConstraintViolations: null, ClassTypeArgs.Length: > 0 }) > 0;
        }

        // Types that were inferred but whose instantiations run no method row are not an inference failure.
        hadConcreteInstantiations = results.Count > 0 || removedWithoutMethodRows;
        hadClassTypeArguments = classTypeArgumentsInferred;

        // A method row runs only on the class instantiation its values infer, and reflection mode applies the
        // same rules (#7118). When the class has class-level [Arguments] rows:
        // - an instantiation that only method rows infer has no class row to supply its constructor
        //   arguments, so its tests fail rather than run with the method row's values as constructor
        //   arguments. A class-level [GenerateGenericTest] listing the same types still supplies them.
        // - an instantiation that only class rows infer, of a method whose rows all infer other types,
        //   has no method row to run, so it yields no test instead of one called without arguments.
        if (testMethod is { IsGenericType: true, IsGenericMethod: false }
            && classArgumentsAttributes.Length > 0
            && (inferringRows is not null || scopesClassMethodSources)
            && rowInstantiations is not null)
        {
            List<ITypeSymbol[]>? generateGenericTestTypes = null;
            foreach (var attribute in testMethod.TypeSymbol.GetAttributes())
            {
                if (attribute.AttributeClass?.IsOrInherits("global::TUnit.Core.GenerateGenericTestAttribute") is true
                    && ExtractTypeArgsFromGenerateGenericTestAttribute(attribute) is { Length: > 0 } typeArgs)
                {
                    (generateGenericTestTypes ??= []).Add(typeArgs);
                }
            }

            // Class-level data sources other than [Arguments] rows. Reflection mode groups their rows by the
            // types of their values, so one whose rows have this instantiation's class type arguments supplies
            // its constructor arguments. The generator reads those types from a typed source's declared type
            // arguments. It cannot see the row types of any other source, so such a source is kept as well.
            List<(AttributeData Attribute, ITypeSymbol[]? ClassTypes)>? otherClassDataSources = null;
            foreach (var attribute in testMethod.TypeSymbol.GetAttributesIncludingBaseTypes())
            {
                if (attribute.AttributeClass is { } attributeClass
                    && !DataSourceAttributeHelper.IsArguments(attributeClass)
                    && DataSourceAttributeHelper.IsDataSourceAttribute(attributeClass))
                {
                    (otherClassDataSources ??= []).Add((attribute, InferClassTypesFromTypedClassDataSource(testMethod.TypeSymbol, attributeClass, compilation)));
                }
            }

            var addUninferredMethodDataSources = uninferredMethodDataSources is not null && MethodParametersReferenceTypeParameters(testMethod);

            // Class rows that cannot infer every type parameter create no instantiation of their own, so they
            // supply the constructor arguments of every instantiation that the method rows infer (#7209).
            // Reflection mode builds those instances from the same rows.
            List<AttributeData>? typeFreeClassRows = null;
            foreach (var classAttr in classArgumentsAttributes)
            {
                if (ClassRowSuppliesNoTypeArguments(testMethod.TypeSymbol, classAttr, testMethod.CompilationContext.Compilation, includePartialRows: true))
                {
                    (typeFreeClassRows ??= []).Add(classAttr);
                }
            }

            foreach (var instantiation in rowInstantiations.Values)
            {
                // Type-free rows also join an instantiation already supplied by a type-bearing class row.
                // Their constructor values still apply when a method row infers the same class types.
                var hadClassRows = instantiation.HasClassRows;
                if (instantiation.HasMethodRows)
                {
                    var hasClassDataSource = hadClassRows;
                    // Uninferred method rows (for example null) were attached to every class above.
                    // They do not establish class types and must not bring in optional constructor rows.
                    // An instantiation no class row made was inferred by whatever method source created it (a typed
                    // source, a parameter attribute or a declared member row), so the type-free rows build its instance (#7390).
                    var hasInferringMethodRow = !hadClassRows
                        || (instantiation.SpecificArgumentsAttribute is { } methodRow
                            && !instantiation.SpecificIsClassRow && InfersClassTypes(methodRow))
                        || instantiation.AdditionalArgumentsAttributes?.Any(InfersClassTypes) == true;
                    if (hasInferringMethodRow)
                    {
                        foreach (var typeFreeClassRow in typeFreeClassRows ?? [])
                        {
                            instantiation.AddRow(typeFreeClassRow, isClassRow: true);
                            hasClassDataSource = true;
                        }
                    }

                    bool InfersClassTypes(AttributeData row) => uninferredMethodDataSources is null
                        || !uninferredMethodDataSources.Any(uninferred => AreSameAttribute(uninferred, row));

                    foreach (var (attribute, classTypes) in hadClassRows ? [] : otherClassDataSources ?? [])
                    {
                        if (GenericClassInferencePolicy.IncludesRow(classTypes is null ? null : InferredTypesMatch(classTypes, instantiation.ClassTypeArgs), includeUninferred: true))
                        {
                            instantiation.AddRow(attribute, isClassRow: true);
                            hasClassDataSource = true;
                        }
                    }

                    // The class data source makes this a class row instantiation after the pass above gave
                    // those the method rows that infer no type, so they join it here, as in reflection mode
                    // As in the policy table (generic-method-inference.md): an instantiation a typed or member source
                    // inferred runs that source alone, and a literal row's runs its rows with the sources that infer no
                    // class types. A typed source that infers other types belongs to its own instantiation, as reflection
                    // mode scopes it (#7390).
                    if (!hadClassRows && hasClassDataSource && addUninferredMethodDataSources)
                    {
                        foreach (var uninferred in uninferredMethodDataSources!)
                        {
                            if (InferClassTypesOfOtherMethodSource(testMethod, uninferred) is { } sourceTypes
                                && !InferredTypesMatch(sourceTypes, instantiation.ClassTypeArgs))
                            {
                                continue;
                            }

                            instantiation.AddRow(uninferred, isClassRow: false);
                        }
                    }

                    instantiation.HasNoClassRow = !hasClassDataSource
                        && (generateGenericTestTypes is null
                            || !generateGenericTestTypes.Any(types => InferredTypesMatch(types, instantiation.ClassTypeArgs)));
                }
                else if (instantiation.HasClassRows && !instantiation.HasMethodRows)
                {
                    results.Remove(instantiation);
                }
            }

            // An instantiation that no row made, inferred from the declared type of a method data source
            // (a [MethodDataSource] returning IEnumerable<object>), has no class row either. Reflection mode
            // infers class type arguments only from class data sources and method [Arguments] rows, so it
            // has no such instantiation. A [GenerateGenericTest] or a class data source of those types still
            // supplies one.
            // Parameter attributes implementing IInfersType<T> still supply theirs, as reflection mode infers them (#7390).
            var parameterInferredClassTypes = InferTypesFromTypedDataSourceForClass(testMethod.TypeSymbol, testMethod.MethodSymbol);
            results.RemoveAll(instantiation =>
                instantiation is { SpecificArgumentsAttribute: null, MethodConstraintViolations: null, ClassTypeArgs.Length: > 0 }
                && (parameterInferredClassTypes is null || !InferredTypesMatch(parameterInferredClassTypes, instantiation.ClassTypeArgs))
                && (generateGenericTestTypes is null || !generateGenericTestTypes.Any(types => InferredTypesMatch(types, instantiation.ClassTypeArgs)))
                && (otherClassDataSources is null || !otherClassDataSources.Any(source => source.ClassTypes is null || InferredTypesMatch(source.ClassTypes, instantiation.ClassTypeArgs))));
        }

        // Reflection mode (ReflectionGenericConstraintViolations in TUnit.Engine) reports class-level
        // [GenerateGenericTest] types first, then class rows, then method rows; each group keeps
        // declaration order. Keep the two in step: the order decides the failed tests' ids.
        classConstraintViolations = classViolations
            .OrderBy(v => v.Source)
            .ThenBy(v => v.Order)
            .Select(v => v.Message)
            .ToList();

        if (testMethod is { IsGenericMethod: true, IsGenericType: false })
        {
            AddUninferredTypeArgumentFailures(testMethod, className, results);
        }

        return results;
    }

    /// <summary>
    /// Reports the data sources of a generic test method whose rows no instantiation runs, because
    /// their declared type does not determine the method's type arguments (an <c>object</c> or
    /// <c>object[]</c> row, say). Reflection mode infers the type arguments from each row's run-time
    /// values, which source-generated mode cannot do. Rather than dropping the rows silently, each of
    /// them fails with a message that says how to fix it. A method with no data source at all fails
    /// once, as it does in reflection mode (#7163).
    /// </summary>
    private static void AddUninferredTypeArgumentFailures(TestMethodMetadata testMethod, string className, List<ConcreteInstantiation> results)
    {
        List<AttributeData>? uncovered = null;
        var hasDataSource = false;

        foreach (var attribute in testMethod.MethodAttributes)
        {
            // [GenerateGenericTest] lists the type arguments, so its types run every data source
            // (or fail their constraints) and no data source has to infer them.
            if (attribute.AttributeClass?.IsOrInherits("global::TUnit.Core.GenerateGenericTestAttribute") is true)
            {
                return;
            }
        }

        foreach (var attribute in testMethod.MethodAttributes)
        {
            if (!DataSourceAttributeHelper.IsDataSourceAttribute(attribute.AttributeClass))
            {
                continue;
            }

            hasDataSource = true;
            if (!IsRunByAnyInstantiation(testMethod, results, attribute))
            {
                (uncovered ??= []).Add(attribute);
            }
        }

        if (hasDataSource && uncovered is null)
        {
            return;
        }

        if (!hasDataSource && results.Count > 0)
        {
            return;
        }

        var methodName = testMethod.MethodSymbol.Name;
        var violations = new List<MethodConstraintViolation>();
        if (uncovered is null)
        {
            violations.Add(new MethodConstraintViolation(
                $"Could not infer the type arguments of generic test method '{methodName}': it has no data source to infer them from. List the type arguments with [GenerateGenericTest].",
                RowSource: null,
                AllMethodDataSources: false));
        }
        else
        {
            foreach (var attribute in uncovered)
            {
                if (DataSourceAttributeHelper.IsMethodSource(attribute.AttributeClass)
                    && InferTypesFromMethodDataSourceRowType(testMethod, attribute) is { } rowTypes
                    && FindInaccessibleType(rowTypes, testMethod.CompilationContext.Compilation) is { } inaccessibleType)
                {
                    violations.Add(new MethodConstraintViolation(
                        $"Could not infer the type arguments of generic test method '{methodName}' from data source [{DescribeDataSource(attribute)}]. "
                        + $"Its rows give the type argument '{inaccessibleType.ToDisplayString()}', which source-generated code cannot name because it is private or protected. "
                        + "Make that type internal or public, or list accessible type arguments with [GenerateGenericTest].",
                        RowSource: attribute,
                        AllMethodDataSources: false));
                    continue;
                }

                violations.Add(CreateUninferredTypeArgumentFailure(methodName, attribute));
            }
        }

        // All failures of one concrete class share one entry, as constraint violations do, so each
        // failing row gets its own data source index and so its own test id.
        var existing = results.FirstOrDefault(r => r.MethodConstraintViolations != null && r.ConcreteClassName == className);
        if (existing != null)
        {
            existing.MethodConstraintViolations!.AddRange(violations);
            return;
        }

        results.Add(new ConcreteInstantiation
        {
            ConcreteClassName = className,
            TypeArguments = [],
            ClassTypeArgs = [],
            MethodTypeArgs = [],
            TestName = methodName,
            MethodName = methodName,
            MethodConstraintViolations = violations,
        });
    }

    private static MethodConstraintViolation CreateUninferredTypeArgumentFailure(string methodName, AttributeData attribute) => new(
        $"Could not infer the type arguments of generic test method '{methodName}' from data source [{DescribeDataSource(attribute)}]. "
        + "Source-generated mode infers type arguments at compile time from the data source's declared type, not from the run-time type of its values, and that declared type does not determine them. "
        + "Declare the data source with a type that does (for example IEnumerable<Func<int>> rather than IEnumerable<object>), or list the type arguments with [GenerateGenericTest].",
        RowSource: attribute,
        AllMethodDataSources: false);

    private static string DescribeDataSource(AttributeData attribute)
    {
        if (attribute.ApplicationSyntaxReference?.GetSyntax() is { } syntax)
        {
            return syntax.ToString();
        }

        var name = attribute.AttributeClass?.Name ?? "DataSource";
        return name.EndsWith("Attribute", StringComparison.Ordinal) ? name.Substring(0, name.Length - "Attribute".Length) : name;
    }

    /// <summary>
    /// Whether the rows of <paramref name="dataSource"/> run, or are reported, on at least one of the
    /// instantiations of a generic method on a non-generic class. This mirrors the data source
    /// selection in <see cref="EmitConcreteDataSources"/>.
    /// </summary>
    private static bool IsRunByAnyInstantiation(TestMethodMetadata testMethod, List<ConcreteInstantiation> results, AttributeData dataSource)
    {
        if (results.Count == 0)
        {
            return false;
        }

        // When the parameters do not use the type arguments, every instantiation runs every data source.
        if (!MethodParametersReferenceTypeParameters(testMethod))
        {
            return true;
        }

        foreach (var instantiation in results)
        {
            if (instantiation.MethodConstraintViolations is { } violations)
            {
                foreach (var violation in violations)
                {
                    if (violation.AllMethodDataSources
                        || (violation.RowSource is { } rowSource && AreSameAttribute(rowSource, dataSource)))
                    {
                        return true;
                    }
                }

                continue;
            }

            // [GenerateGenericTest] and IInfersType<T> instantiations run every method data source.
            if (instantiation.SpecificArgumentsAttribute is null || instantiation.IsSpecificMethodDataSource(dataSource))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The failure message for a method-level [GenerateGenericTest] whose type arguments do not match the
    /// method's type parameters or that names a null or pointer type, or null when it is valid. Reflection mode
    /// (<c>GetGenerateGenericTestArityError</c> in TUnit.Engine) builds the text from the same
    /// <see cref="TUnit.Core.Helpers.GenerateGenericTestArityMessages"/> (#7222).
    /// </summary>
    private static string? DescribeGenerateGenericTestArityError(string methodName, ITypeSymbol?[]? typeArguments, int methodTypeParameterCount)
        // A null or a pointer cannot be a type argument: a call to M<int*>() would not compile. The rule itself is
        // shared with reflection mode.
        => TUnit.Core.Helpers.GenerateGenericTestArityMessages.Validate(methodName,
            typeArguments?.Select(static t => t is null
                ? (TUnit.Core.Helpers.GenerateGenericTestArityMessages.NullTypeName, true)
                : (GetRuntimeTypeName(t), t.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)).ToArray(),
            methodTypeParameterCount);

    /// <summary>
    /// Puts the failures that came from a method-level [GenerateGenericTest] in the attributes' declaration
    /// order. They keep the slots they already fill, so the other failures do not move.
    /// </summary>
    private static void SortByGenerateGenericTestOrder(List<MethodConstraintViolation> violations, List<AttributeData> generateGenericTestAttributes)
    {
        var slots = new List<int>();
        var ordered = new List<(int Order, int Slot, MethodConstraintViolation Violation)>();
        for (var i = 0; i < violations.Count; i++)
        {
            var order = violations[i].GenerateGenericTest is { } attribute ? generateGenericTestAttributes.IndexOf(attribute) : -1;
            if (order >= 0)
            {
                slots.Add(i);
                ordered.Add((order, i, violations[i]));
            }
        }

        ordered.Sort(static (a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.Slot.CompareTo(b.Slot));
        for (var i = 0; i < slots.Count; i++)
        {
            violations[slots[i]] = ordered[i].Violation;
        }
    }

    /// <summary>
    /// The type arguments a GenerateGenericTestAttribute declares, with a null element where it lists null,
    /// as reflection mode reads TypeArguments, so the arity check counts and rejects it (#7222).
    /// </summary>
    private static ITypeSymbol?[]? ExtractDeclaredTypeArgsFromGenerateGenericTestAttribute(AttributeData attr)
    {
        if (attr.ConstructorArguments.Length == 0)
        {
            return null;
        }

        var firstArg = attr.ConstructorArguments[0];
        if (firstArg.Kind == TypedConstantKind.Array)
        {
            return firstArg.IsNull ? null : firstArg.Values.Select(static v => v.Value as ITypeSymbol).ToArray();
        }

        return [firstArg.Value as ITypeSymbol];
    }

    /// <summary>
    /// Extracts type arguments from a GenerateGenericTestAttribute's constructor arguments.
    /// The attribute takes params Type[] in its constructor.
    /// </summary>
    private static ITypeSymbol[]? ExtractTypeArgsFromGenerateGenericTestAttribute(AttributeData attr)
    {
        if (attr.ConstructorArguments.Length == 0)
        {
            return null;
        }

        var firstArg = attr.ConstructorArguments[0];

        // params Type[] can appear as a single array argument or as individual arguments
        if (firstArg.Kind == TypedConstantKind.Array)
        {
            // Any type, an array such as typeof(int[]) too, as reflection mode reads TypeArguments
            return firstArg.Values
                .Where(v => v.Value is ITypeSymbol)
                .Select(v => (ITypeSymbol)v.Value!)
                .ToArray();
        }

        // Single Type argument (params expansion)
        if (firstArg.Value is ITypeSymbol singleType)
        {
            return [singleType];
        }

        return null;
    }

    /// <summary>
    /// Emits instance creation code for a concrete type.
    /// </summary>
    private static void EmitConcreteInstanceCreation(CodeWriter writer, TestMethodMetadata testMethod, string concreteClassName, ConcreteInstantiation entry, string requiredConstructorCache)
    {
        if (InstanceFactoryGenerator.HasClassConstructorAttribute(testMethod.TypeSymbol))
        {
            writer.AppendLine("throw new global::System.NotSupportedException(\"Instance creation for classes with ClassConstructor attribute is handled at runtime\");");
        }
        else if (entry.HasNoClassRow)
        {
            writer.AppendLine($"throw new global::System.InvalidOperationException(\"{EscapeString(NoClassRowForMethodRowMessage)}\");");
        }
        else if (entry.HasParameterizedConstructor && GetClassDataSourcePartition(testMethod, entry) is { } partition)
        {
            // Some class rows come from data sources whose row types are known only at run time, so every
            // test's row reaches the constructor through args (#7210)
            if (partition.Fallback == GenericClassInferencePolicy.RowFallback.NoClassRow)
            {
                // No row of any class data source inferred these types, so the partition yields one empty row
                writer.AppendLine($"if (args.Length == 0) throw new global::System.InvalidOperationException(\"{EscapeString(NoClassRowForMethodRowMessage)}\");");
            }

            if (partition.Fallback == GenericClassInferencePolicy.RowFallback.AllRows || !entry.HasClassRows)
            {
                // Rows of other types may build the instance, converted to the parameter types (#7161)
                var constructedType = testMethod.TypeSymbol.Construct(entry.ClassTypeArgs);
                writer.AppendRaw(InstanceFactoryGenerator.GenerateInstanceFactoryBody(constructedType, GetClassRowConstructor(constructedType), requiredConstructorCache));
            }
            else
            {
                var constructedType = testMethod.TypeSymbol.Construct(entry.ClassTypeArgs);
                writer.AppendRaw(InstanceFactoryGenerator.GenerateInstanceFactoryBody(constructedType, GetClassRowConstructor(constructedType), requiredConstructorCache));
            }
        }
        else if (entry.HasParameterizedConstructor && !entry.HasClassRows && entry.ClassTypeArgs.Length > 0)
        {
            // No class row infers these types, so the constructor arguments come from class-level data
            // sources of any type, such as a [MethodDataSource] or a class row of another type under a
            // [GenerateGenericTest]. Convert them to the parameter types, as reflection mode does (#7161).
            var constructedType = testMethod.TypeSymbol.Construct(entry.ClassTypeArgs);
            writer.AppendRaw(InstanceFactoryGenerator.GenerateInstanceFactoryBody(constructedType, GetClassRowConstructor(constructedType), requiredConstructorCache));
        }
        else if (entry.HasParameterizedConstructor)
        {
            // Multiple rows can carry boxed numeric or string values that the default binder cannot
            // convert (notably to decimal). Use the same CastHelper conversions as ordinary factories,
            // with the constructor used to bind and infer the class rows.
            var constructedType = testMethod.TypeSymbol.Construct(entry.ClassTypeArgs);
            writer.AppendRaw(InstanceFactoryGenerator.GenerateInstanceFactoryBody(constructedType, GetClassRowConstructor(constructedType), requiredConstructorCache));
        }
        else if (!testMethod.IsGenericType)
        {
            // A non-generic class (an inherited test, or a generic method's class): InstanceFactoryGenerator
            // passes the constructor arguments and sets required properties
            writer.AppendRaw(InstanceFactoryGenerator.GenerateInstanceFactoryBody(testMethod.TypeSymbol));
        }
        else if (entry.ClassTypeArgs.Length > 0)
        {
            // Generic class with resolved type args: construct the concrete closed type
            var constructedType = testMethod.TypeSymbol.Construct(entry.ClassTypeArgs);
            writer.AppendRaw(InstanceFactoryGenerator.GenerateInstanceFactoryBody(constructedType));
        }
        else
        {
            writer.AppendLine($"return new {concreteClassName}();");
        }
    }

    /// <summary>
    /// Emits the invoke body for a concrete type instantiation.
    /// </summary>
    private static void EmitConcreteInvokeBody(CodeWriter writer, TestMethodMetadata testMethod, ConcreteInstantiation entry)
    {
        var methodName = entry.MethodName;
        var cancellationTokenCount = testMethod.MethodSymbol.Parameters.Count(p =>
            p.Type.IsCancellationToken());
        var returnPattern = GetReturnPattern(testMethod.MethodSymbol);

        if (entry.MethodConstraintViolations is [var violation, ..])
        {
            // The method cannot be called with these type arguments (it would not compile). The
            // entry's data sources already fail test building, so this body is never reached.
            writer.AppendLine($"return new global::System.Threading.Tasks.ValueTask(global::System.Threading.Tasks.Task.FromException(new global::TUnit.Core.Exceptions.GenericTypeResolutionException(\"{EscapeString(violation.Message)}\")));");
            return;
        }

        // A trailing params/array parameter collects the remaining row values, a row may leave out
        // optional parameters (#7146), and a single tuple parameter takes either the whole row or its
        // spread elements, which the positional casts below cannot express. Bind them like a
        // non-generic method instead, using the parameters of the closed method.
        if ((entry.MethodTypeArgs.Length > 0 || entry.ClassTypeArgs.Length > 0)
            && TryGetClosedParametersForSharedBinder(testMethod, entry) is { } closedParameters)
        {
            var invokedName = entry.MethodTypeArgs.Length > 0
                ? $"{methodName}<{string.Join(", ", entry.MethodTypeArgs.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)))}>"
                : methodName;
            GenerateConcreteTestInvokerBody(writer, invokedName, returnPattern, cancellationTokenCount, closedParameters);
        }
        // For any generic context (class or method), we need to substitute type parameters
        else if (entry.MethodTypeArgs.Length > 0 || entry.ClassTypeArgs.Length > 0)
        {
            // Build the method call with proper type substitution
            var parameterCasts = new List<string>();
            // Row values hold only the data parameters; the engine supplies the CancellationToken,
            // so a token before a data parameter must not shift the row index.
            var dataArgIndex = 0;
            for (var i = 0; i < testMethod.MethodSymbol.Parameters.Length; i++)
            {
                var param = testMethod.MethodSymbol.Parameters[i];
                if (param.Type.IsCancellationToken())
                {
                    parameterCasts.Add("cancellationToken");
                }
                else
                {
                    var paramType = SubstituteTypeParameters(param.Type, testMethod, entry.ClassTypeArgs, entry.MethodTypeArgs);
                    var argument = $"args[{dataArgIndex++.ToString(CultureInfo.InvariantCulture)}]";
                    parameterCasts.Add(TupleArgumentHelper.GenerateCastExpression(paramType, argument));
                }
            }

            string methodCall;
            if (entry.MethodTypeArgs.Length > 0)
            {
                var methodTypeArgsString = string.Join(", ", entry.MethodTypeArgs.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
                methodCall = $"instance.{methodName}<{methodTypeArgsString}>({string.Join(", ", parameterCasts)})";
            }
            else
            {
                methodCall = $"instance.{methodName}({string.Join(", ", parameterCasts)})";
            }

            // Wrap in try-catch
            writer.AppendLine("try");
            writer.AppendLine("{");
            writer.Indent();

            switch (returnPattern)
            {
                case TestReturnPattern.Void:
                    writer.AppendLine($"{methodCall};");
                    writer.AppendLine("return default(global::System.Threading.Tasks.ValueTask);");
                    break;
                case TestReturnPattern.ValueTask:
                    writer.AppendLine($"return {methodCall};");
                    break;
                case TestReturnPattern.ValueTaskOfT:
                    writer.AppendLine($"return new global::System.Threading.Tasks.ValueTask({methodCall}.AsTask());");
                    break;
                case TestReturnPattern.Task:
                    writer.AppendLine($"return new global::System.Threading.Tasks.ValueTask({methodCall});");
                    break;
                default:
                    writer.AppendLine($"return global::TUnit.Core.AsyncConvert.Convert(() => {methodCall});");
                    break;
            }

            writer.Unindent();
            writer.AppendLine("}");
            writer.AppendLine("catch (global::System.Exception ex)");
            writer.AppendLine("{");
            writer.Indent();
            writer.AppendLine("return new global::System.Threading.Tasks.ValueTask(global::System.Threading.Tasks.Task.FromException(ex));");
            writer.Unindent();
            writer.AppendLine("}");
        }
        else
        {
            // Non-generic — use standard invoke (shouldn't normally reach here for generic path)
            var parametersFromArgs = testMethod.MethodSymbol.Parameters
                .Where(p => !p.Type.IsCancellationToken())
                .ToArray();
            GenerateConcreteTestInvokerBody(writer, methodName, returnPattern, cancellationTokenCount, parametersFromArgs);
        }
    }

    /// <summary>
    /// Returns the data-bound (non-CancellationToken) parameters of the closed test method when the
    /// last one collects trailing arguments (<c>params T[]</c> or a plain array), when any of them
    /// is optional, so a row may supply fewer values than there are parameters, or when the only
    /// one is a tuple. Returns null when there is no such parameter, or the closed method cannot be built.
    /// </summary>
    private static IParameterSymbol[]? TryGetClosedParametersForSharedBinder(TestMethodMetadata testMethod, ConcreteInstantiation entry)
    {
        var parameters = testMethod.MethodSymbol.Parameters
            .Where(p => !p.Type.IsCancellationToken())
            .ToArray();

        // The shared binder passes the test's token to every CancellationToken parameter, so a method
        // declaring several no longer needs the positional path.
        var collectsTrailingArguments = parameters.Length > 0 && parameters[parameters.Length - 1].CollectsTrailingArguments();
        var hasOptionalParameters = parameters.Any(p => p.HasExplicitDefaultValue || p.IsOptional);
        var bindsByShape = collectsTrailingArguments || hasOptionalParameters;
        if (!bindsByShape && parameters.Length != 1)
        {
            return null;
        }

        // Keep the method as discovered: an inherited method already carries the type arguments its
        // derived class supplied to the base (e.g. Derived : Base<int> gives int[] for T[]).
        var method = testMethod.MethodSymbol;

        if (entry.ClassTypeArgs.Length > 0)
        {
            if (testMethod.TypeSymbol.OriginalDefinition.TypeParameters.Length != entry.ClassTypeArgs.Length)
            {
                return null;
            }

            // Close the test class, then find the method on it or on one of its (now closed) base types.
            var definition = testMethod.MethodSymbol.OriginalDefinition;
            IMethodSymbol? closedMethod = null;
            for (INamedTypeSymbol? type = testMethod.TypeSymbol.OriginalDefinition.Construct(entry.ClassTypeArgs);
                 type is not null && closedMethod is null;
                 type = type.BaseType)
            {
                closedMethod = type.GetMembers(definition.Name)
                    .OfType<IMethodSymbol>()
                    .FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, definition));
            }

            if (closedMethod is null)
            {
                return null;
            }

            method = closedMethod;
        }

        if (entry.MethodTypeArgs.Length > 0)
        {
            if (method.TypeParameters.Length != entry.MethodTypeArgs.Length
                || !SymbolEqualityComparer.Default.Equals(method.ConstructedFrom, method))
            {
                return null;
            }

            method = method.Construct(entry.MethodTypeArgs);
        }

        // Select by the declared positions: once closed, a data parameter of type T can itself be a
        // CancellationToken (e.g. [GenerateGenericTest(typeof(CancellationToken))]) and must stay a data argument.
        var closedParameters = method.Parameters;
        if (!bindsByShape
            && (closedParameters[parameters[0].Ordinal].Type is not INamedTypeSymbol singleParameterType
                || !singleParameterType.IsTupleType && !IsReferenceTuple(singleParameterType)))
        {
            return null;
        }

        return parameters
            .Select(p => closedParameters[p.Ordinal])
            .ToArray();
    }

    /// <summary>
    /// Emits attribute factory code for a concrete instantiation.
    /// </summary>
    private static void EmitConcreteAttributeFactory(CodeWriter writer, TestMethodMetadata testMethod, ConcreteInstantiation entry)
    {
        // Build filtered attributes
        var filteredAttributes = new List<AttributeData>();

        foreach (var attr in testMethod.MethodSymbol.GetAttributes())
        {
            if (DataSourceAttributeHelper.IsArguments(attr.AttributeClass) && entry.SpecificArgumentsAttribute != null)
            {
                // An entry with merged rows emits one test per row from a shared attribute list, so
                // listing every row here would let one row's Skip/DisplayName/Categories (applied in
                // ArgumentsAttribute.OnTestRegistered) leak into its siblings. Leave the rows out:
                // TestBuilder appends the data source that produced each test to that test's
                // attributes, as it does for non-generic methods, whose list omits data sources too.
                if (!entry.HasMergedRows && entry.IsSpecificMethodDataSource(attr))
                {
                    filteredAttributes.Add(attr);
                }
            }
            else
            {
                filteredAttributes.Add(attr);
            }
        }

        filteredAttributes.AddRange(GetAttributesInheritedFromOverriddenMethods(testMethod.MethodSymbol));
        filteredAttributes.AddRange(testMethod.TypeSymbol.GetAttributesIncludingBaseTypes());
        filteredAttributes.AddRange(testMethod.TypeSymbol.ContainingAssembly.GetAttributes());

        writer.AppendLine("return new global::System.Attribute[]");
        writer.AppendLine("{");
        writer.Indent();
        testMethod.CompilationContext.AttributeWriter.WriteAttributes(writer, filteredAttributes);
        writer.Unindent();
        writer.AppendLine("};");
    }

    /// <summary>
    /// Emits the TestEntry field values for a concrete instantiation.
    /// </summary>
    private static void EmitTestEntryFields(CodeWriter writer, TestMethodMetadata testMethod, ConcreteInstantiation entry, int entryIndex, int groupIndex)
    {
        var methodName = entry.TestName;
        var namespaceName = testMethod.TypeSymbol.GetMetadataNamespace();
        var simpleClassName = testMethod.TypeSymbol.GetNestedClassName();

        // For generic classes, include type arguments in the class name
        string displayClassName;
        if (entry.ClassTypeArgs.Length > 0)
        {
            var typeArgsStr = string.Join(",", entry.ClassTypeArgs.Select(t => t.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
            displayClassName = $"{simpleClassName}<{typeArgsStr}>";
        }
        else
        {
            displayClassName = simpleClassName;
        }

        var fullyQualifiedName = string.IsNullOrEmpty(namespaceName)
            ? $"{displayClassName}.{methodName}"
            : $"{namespaceName}.{displayClassName}.{methodName}";

        writer.AppendLine($"methodName: \"{EscapeString(entry.TestName)}\",");
        writer.AppendLine($"fullyQualifiedName: \"{EscapeString(fullyQualifiedName)}\",");

        // The test name drops namespaces, so give the test id the fully qualified type arguments
        // to keep instantiations over same-named types from different namespaces distinct.
        if (entry.MethodTypeArgs.Length > 0)
        {
            var identity = $"<{string.Join(", ", entry.MethodTypeArgs.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)))}>";
            writer.AppendLine($"methodTypeArgumentsIdentity: \"{EscapeString(identity)}\",");
        }
        if (testMethod.InheritanceDepth > 0)
        {
            writer.AppendLine($"inheritanceDepth: {testMethod.InheritanceDepth.ToString(CultureInfo.InvariantCulture)},");
        }
        WriteSourceLocationArguments(writer, testMethod.FilePath ?? "", testMethod.LineNumber,
            testMethod.StartColumnNumber, testMethod.EndLineNumber, testMethod.EndColumnNumber);
        WriteFilterDataArguments(writer, testMethod);

        // Data sources
        EmitConcreteDataSources(writer, testMethod, entry);

        // Dependencies
        var depsExpr = PreGenerateDependenciesExpression(testMethod.MethodSymbol);
        if (depsExpr != null)
        {
            writer.AppendLine($"dependencies: {depsExpr},");
        }

        if (TryGetClosedParametersForSharedBinder(testMethod, entry) is { } closedParameters
            && closedParameters.All(parameter => !CodeGenerationHelpers.ContainsTypeParameter(parameter.Type))
            && closedParameters.Any(parameter => parameter.Type is INamedTypeSymbol tuple
                && (tuple.IsTupleType || IsReferenceTuple(tuple))))
        {
            // The factories and engine bind using ParameterMetadata.Type, so close that metadata
            // as well as the invoker. Keep attributes and lazy reflection access from the original.
            var parameters = testMethod.MethodSymbol.Parameters.Select(parameter =>
            {
                var closed = closedParameters.FirstOrDefault(p => p.Ordinal == parameter.Ordinal);
                var original = $"__mm_0.Parameters[{parameter.Ordinal.ToString(CultureInfo.InvariantCulture)}]";
                return closed is null ? original
                    : $"{original} with {{ Type = typeof({closed.Type.GloballyQualified()}), TypeInfo = new global::TUnit.Core.ConcreteType(typeof({closed.Type.GloballyQualified()})) }}";
            });
            writer.AppendLine($"methodMetadata: __mm_0 with {{ Parameters = new global::TUnit.Core.ParameterMetadata[] {{ {string.Join(", ", parameters)} }} }},");
        }
        else
        {
            writer.AppendLine($"methodMetadata: __mm_0,");
        }
        writer.AppendLine($"createInstance: __CreateInstance_{groupIndex.ToString(CultureInfo.InvariantCulture)},");
        writer.AppendLine($"invokeBody: __Invoke_{groupIndex.ToString(CultureInfo.InvariantCulture)},");
        writer.AppendLine($"methodIndex: {entryIndex.ToString(CultureInfo.InvariantCulture)},");
        writer.AppendLine($"createAttributes: __Attributes_{groupIndex.ToString(CultureInfo.InvariantCulture)},");
        writer.AppendLine($"attributeGroupIndex: {entryIndex.ToString(CultureInfo.InvariantCulture)}),");
    }

    /// <summary>
    /// Writes the optional filter-data named arguments (categories, properties, hasDataSource,
    /// repeatCount, dependsOn) for a TestEntryFactory.Create call, omitting factory defaults.
    /// </summary>
    private static void WriteFilterDataArguments(CodeWriter writer, TestMethodMetadata testMethod, bool includeHasDataSource = true)
    {
        var categories = ExtractCategories(testMethod);
        if (categories.Count > 0)
        {
            writer.AppendLine($"categories: new string[] {{ {string.Join(", ", categories.Select(c => $"\"{EscapeString(c)}\""))} }},");
        }

        var properties = ExtractProperties(testMethod);
        if (properties.Length > 0)
        {
            writer.AppendLine($"properties: new string[] {{ {string.Join(", ", properties.Select(p => $"\"{EscapeString(p)}\""))} }},");
        }

        if (includeHasDataSource && HasDataSources(testMethod))
        {
            writer.AppendLine("hasDataSource: true,");
        }

        var repeatCount = ExtractRepeatCount(testMethod);
        if (repeatCount != 0)
        {
            writer.AppendLine($"repeatCount: {repeatCount.ToString(CultureInfo.InvariantCulture)},");
        }

        var dependsOn = ExtractDependsOn(testMethod);
        if (dependsOn.Length > 0)
        {
            writer.AppendLine($"dependsOn: new string[] {{ {string.Join(", ", dependsOn.Select(d => $"\"{EscapeString(d)}\""))} }},");
        }
    }

    /// <summary>
    /// Emits data source fields for a concrete test entry.
    /// </summary>
    private static void EmitConcreteDataSources(CodeWriter writer, TestMethodMetadata testMethod, ConcreteInstantiation entry)
    {
        var methodSymbol = testMethod.MethodSymbol;
        var typeSymbol = testMethod.TypeSymbol;

        // Construct concrete type for data source generation
        INamedTypeSymbol concreteTypeSymbol = typeSymbol;
        if (testMethod.IsGenericType && entry.ClassTypeArgs.Length > 0)
        {
            var classTypeArgCount = typeSymbol.TypeParameters.Length;
            if (classTypeArgCount > 0 && entry.TypeArguments.Length >= classTypeArgCount)
            {
                concreteTypeSymbol = typeSymbol.Construct(entry.ClassTypeArgs);
            }
        }

        // Match the concrete invoker: an open T may close to a one-element tuple.
        var keepSingleElementTupleWhole = TryGetClosedParametersForSharedBinder(testMethod, entry) is { } closedParameters
            ? HasSingleElementTupleParameter(closedParameters)
            : HasSingleElementTupleParameter(methodSymbol.Parameters);

        // Method data sources
        List<AttributeData> methodDataSources;
        AttributeData[] classDataSources;
        ClassDataSourcePartition? classDataSourcePartition = null;

        if (entry.SpecificArgumentsAttribute != null)
        {
            if (!MethodParametersReferenceTypeParameters(testMethod))
            {
                // The method's parameters do not depend on any inferred type, so its data sources
                // play no part in choosing the instantiation: every one of them applies, as on a
                // non-generic class (#7106).
                methodDataSources = methodSymbol.GetAttributes()
                    .Where(a => DataSourceAttributeHelper.IsDataSourceAttribute(a.AttributeClass))
                    .ToList();
            }
            else
            {
                methodDataSources = methodSymbol.GetAttributes()
                    .Where(entry.IsSpecificMethodDataSource)
                    .ToList();

                if (testMethod is { IsGenericType: true, IsGenericMethod: true } && !entry.HasMethodRows)
                {
                    // Only the method rows that infer this entry's method type arguments: a row that
                    // infers other types belongs to another instantiation (or fails its constraints).
                    var compilation = testMethod.CompilationContext.Compilation;
                    var additionalMethodDataSources = methodSymbol.GetAttributes()
                        .Where(a => DataSourceAttributeHelper.IsArguments(a.AttributeClass) &&
                                    !entry.IsSpecificMethodDataSource(a) &&
                                    InferredTypesMatch(InferTypesFromArgumentsAttribute(methodSymbol, a, compilation), entry.MethodTypeArgs));
                    methodDataSources.AddRange(additionalMethodDataSources);
                }
            }

            classDataSourcePartition = GetClassDataSourcePartition(testMethod, entry);
            classDataSources = classDataSourcePartition is not null
                ? classDataSourcePartition.DataSources
                : entry.HasClassRows || entry.HasNoClassRow
                ? typeSymbol.GetAttributesIncludingBaseTypes()
                    .Where(entry.IsSpecificClassDataSource)
                    .ToArray()
                // Only method rows inferred this instantiation, so no class row is scoped to it. Its
                // constructor arguments come from every class-level data source, as for a
                // [GenerateGenericTest] instantiation, and as reflection mode builds it (#7161).
                : typeSymbol.GetAttributesIncludingBaseTypes()
                    .Where(a => DataSourceAttributeHelper.IsDataSourceAttribute(a.AttributeClass))
                    .ToArray();
        }
        else
        {
            methodDataSources = methodSymbol.GetAttributes()
                .Where(a => DataSourceAttributeHelper.IsDataSourceAttribute(a.AttributeClass))
                .ToList();

            classDataSources = typeSymbol.GetAttributesIncludingBaseTypes()
                .Where(a => DataSourceAttributeHelper.IsDataSourceAttribute(a.AttributeClass))
                .ToArray();
        }

        if (entry.MethodConstraintViolations is { Count: > 0 } violations)
        {
            // Replace the method data sources with ones whose rows fail test building with the
            // constraint message: one failed test per invalid row, as reflection mode reports.
            var dsWriter = new CodeWriter(includeHeader: false);
            dsWriter.AppendLine("new global::TUnit.Core.IDataSourceAttribute[]");
            dsWriter.AppendLine("{");
            dsWriter.Indent();
            var allMethodDataSources = methodSymbol.GetAttributes()
                .Where(a => DataSourceAttributeHelper.IsDataSourceAttribute(a.AttributeClass))
                .ToList();
            var wrapsInstanceDataSource = false;
            foreach (var violation in violations)
            {
                var rowSources = violation.RowSource is { } rowSource
                    ? [rowSource]
                    : violation.AllMethodDataSources ? allMethodDataSources : [];
                var message = $"\"{EscapeString(violation.Message)}\"";
                wrapsInstanceDataSource |= rowSources.Any(AccessesInstanceData);

                if (rowSources.Count == 0)
                {
                    dsWriter.AppendLine($"global::TUnit.Core.GenericConstraintViolationDataSource.Create({message}),");
                    continue;
                }

                foreach (var rowSourceAttribute in rowSources)
                {
                    var rowWriter = new CodeWriter(includeHeader: false);
                    GenerateDataSourceAttribute(rowWriter, testMethod.CompilationContext, rowSourceAttribute, methodSymbol, concreteTypeSymbol, keepSingleElementTupleWhole);
                    dsWriter.AppendLine($"global::TUnit.Core.GenericConstraintViolationDataSource.Create({message}, {rowWriter.ToString().Trim().TrimEnd(',')}),");
                }
            }
            dsWriter.Unindent();
            dsWriter.Append("}");
            writer.AppendLine($"testDataSources: {dsWriter},");

            // With a method-level [GenerateGenericTest], the failures do not repeat for each class row:
            // reflection mode reports them in one entry with no class data sources
            // (GenericConstraintViolationTestMetadata.Create in ResolveMethodInstantiations). Without one,
            // reflection mode keeps the class data sources and fails each method row once per class row, so
            // this entry keeps them too. A wrapped instance data source still reads its rows from a test class
            // instance, so it keeps the class data sources that build that instance, as reflection mode does
            // when it resolves those rows (#7344).
            var hasMethodGenerateGenericTest = methodSymbol.GetAttributes()
                .Any(static a => a.AttributeClass?.IsOrInherits("global::TUnit.Core.GenerateGenericTestAttribute") is true);
            if (hasMethodGenerateGenericTest && !wrapsInstanceDataSource)
            {
                classDataSources = [];
            }
        }
        else if (methodDataSources.Count > 0)
        {
            var dsWriter = new CodeWriter(includeHeader: false);
            dsWriter.AppendLine("new global::TUnit.Core.IDataSourceAttribute[]");
            dsWriter.AppendLine("{");
            dsWriter.Indent();
            foreach (var attr in methodDataSources)
            {
                GenerateDataSourceAttribute(dsWriter, testMethod.CompilationContext, attr, methodSymbol, concreteTypeSymbol, keepSingleElementTupleWhole);
            }
            dsWriter.Unindent();
            dsWriter.Append("}");
            writer.AppendLine($"testDataSources: {dsWriter},");
        }

        if (classDataSources.Length > 0)
        {
            var dsWriter = new CodeWriter(includeHeader: false);
            // A partition whose sources are all compile-time rows only filters which sources this instantiation reads.
            var wrapsPartition = classDataSourcePartition is { PartitionedIndices.Length: > 0 };
            if (wrapsPartition)
            {
                // Splits the rows of the sources whose row types the generator cannot see by the class type
                // arguments they infer, as reflection mode does at discovery (#7210)
                var typeArguments = string.Join(", ", entry.ClassTypeArgs.Select(t => $"typeof({t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)})"));
                dsWriter.Append($"global::TUnit.Core.GenericClassRowPartition.Create(new global::System.Type[] {{ {typeArguments} }}, global::TUnit.Core.GenericClassRowFallback.{classDataSourcePartition!.Fallback}, ");
            }
            dsWriter.AppendLine("new global::TUnit.Core.IDataSourceAttribute[]");
            dsWriter.AppendLine("{");
            dsWriter.Indent();
            foreach (var attr in classDataSources)
            {
                GenerateDataSourceAttribute(dsWriter, testMethod.CompilationContext, attr, GetClassSourceConstructor(concreteTypeSymbol, attr, testMethod), concreteTypeSymbol);
            }
            dsWriter.Unindent();
            dsWriter.Append("}");
            if (wrapsPartition)
            {
                dsWriter.Append($", {string.Join(", ", classDataSourcePartition!.PartitionedIndices.Select(i => i.ToString(CultureInfo.InvariantCulture)))})");
            }
            writer.AppendLine($"classDataSources: {dsWriter},");
        }
    }

    /// <summary>
    /// The class data sources of an instantiation whose rows are split at run time by the class type arguments they
    /// infer. <paramref name="PartitionedIndices"/> are the sources whose row types the generator cannot see.
    /// </summary>
    private sealed record ClassDataSourcePartition(AttributeData[] DataSources, int[] PartitionedIndices, GenericClassInferencePolicy.RowFallback Fallback);

    /// <summary>
    /// For an instantiation of a generic class whose class-level data sources include one whose row types the
    /// generator cannot see (a [MethodDataSource] returning <c>IEnumerable&lt;object&gt;</c>, say), the class data
    /// sources to give its tests. Reflection mode groups class rows by the types of their values at discovery,
    /// so each such source joins every instantiation and yields, at run time, only the rows whose values infer
    /// its class type arguments (#7210). When no row infers them and no class row known at compile time does, the
    /// instantiation falls back as reflection mode does: with class-level [Arguments] rows, no class row supplies
    /// its constructor arguments (#7118); otherwise every class row does, converted (#7161). Null when the class
    /// has no such source, or the instantiation's class data sources are not scoped to it.
    /// </summary>
    private static ClassDataSourcePartition? GetClassDataSourcePartition(TestMethodMetadata testMethod, ConcreteInstantiation entry)
    {
        if (!testMethod.IsGenericType || entry.ClassTypeArgs.Length == 0 || entry.SpecificArgumentsAttribute is null)
        {
            return null;
        }

        var typeSymbol = testMethod.TypeSymbol;
        var allClassDataSources = typeSymbol.GetAttributesIncludingBaseTypes()
            .Where(a => DataSourceAttributeHelper.IsDataSourceAttribute(a.AttributeClass))
            .ToArray();

        // A class-level [Arguments] row is typed by its values; other sources by their declared type arguments
        var hasClassArgumentsRows = false;
        var isUntyped = new bool[allClassDataSources.Length];
        var classTypes = new ITypeSymbol[]?[allClassDataSources.Length];
        for (var i = 0; i < allClassDataSources.Length; i++)
        {
            var attributeClass = allClassDataSources[i].AttributeClass!;
            if (DataSourceAttributeHelper.IsArguments(attributeClass))
            {
                hasClassArgumentsRows = true;
                continue;
            }

            classTypes[i] = InferClassTypesFromTypedClassDataSource(typeSymbol, attributeClass, testMethod.CompilationContext.Compilation);
            isUntyped[i] = classTypes[i] is null;
        }

        // A source no constructor parameter can take a class type from supplies only constructor values: every
        // instantiation reads all of its rows, unpartitioned, as reflection mode's type-free rows (#7358).
        var isTypeFree = new bool[allClassDataSources.Length];
        for (var i = 0; i < allClassDataSources.Length; i++)
        {
            if (isUntyped[i] && ClassRowSuppliesNoTypeArguments(typeSymbol, allClassDataSources[i], testMethod.CompilationContext.Compilation))
            {
                isTypeFree[i] = true;
                isUntyped[i] = false;
            }
        }

        if (Array.IndexOf(isUntyped, true) < 0)
        {
            return null;
        }

        var dataSources = new List<AttributeData>(allClassDataSources.Length);
        var partitionedIndices = new List<int>();
        var hasCompileTimeClassRow = false;

        if (entry.HasClassRows || entry.HasNoClassRow)
        {
            // The class rows scoped to this instantiation, with every untyped source, in declaration order
            for (var i = 0; i < allClassDataSources.Length; i++)
            {
                // An own-class member whose declared rows infer other class types reads no rows here, as reflection
                // groups them (#7333).
                if (isUntyped[i] && InferClassTypesFromOwnMemberSource(testMethod, allClassDataSources[i]) is { } memberTypes
                    && !InferredTypesMatch(memberTypes, entry.ClassTypeArgs))
                {
                    continue;
                }

                if (isUntyped[i] && entry.SpecificIsClassRow && ReferenceEquals(entry.SpecificArgumentsAttribute, allClassDataSources[i]))
                {
                    // An own-class member whose declared rows closed this instantiation through the constructor they fit
                    // is its class row: its rows are known to bind, so they are not re-partitioned (#7333, #7365).
                    hasCompileTimeClassRow = true;
                    dataSources.Add(allClassDataSources[i]);
                }
                else if (isUntyped[i])
                {
                    // Other untyped sources, joined members included, stay partitioned at run time (a null collection,
                    // say, yields no row).
                    partitionedIndices.Add(dataSources.Count);
                    dataSources.Add(allClassDataSources[i]);
                }
                else if (entry.IsSpecificClassDataSource(allClassDataSources[i]) || isTypeFree[i])
                {
                    hasCompileTimeClassRow = true;
                    dataSources.Add(allClassDataSources[i]);
                }
            }
        }
        else
        {
            // Only method rows inferred this instantiation. A typed source of these types supplies its class rows;
            // without one, every class data source may build the instance (#7161).
            var matchesTypedSource = new bool[allClassDataSources.Length];
            for (var i = 0; i < allClassDataSources.Length; i++)
            {
                matchesTypedSource[i] = classTypes[i] is { } types && InferredTypesMatch(types, entry.ClassTypeArgs);
                hasCompileTimeClassRow |= matchesTypedSource[i];
            }

            for (var i = 0; i < allClassDataSources.Length; i++)
            {
                if (isUntyped[i])
                {
                    partitionedIndices.Add(dataSources.Count);
                    dataSources.Add(allClassDataSources[i]);
                }
                else if (!hasCompileTimeClassRow || matchesTypedSource[i] || isTypeFree[i])
                {
                    dataSources.Add(allClassDataSources[i]);
                }
            }
        }

        var fallback = GenericClassInferencePolicy.SelectRowFallback(hasCompileTimeClassRow, hasClassArgumentsRows);

        return new ClassDataSourcePartition(dataSources.ToArray(), partitionedIndices.ToArray(), fallback);
    }

    /// <summary>
    /// Whether any test method parameter's type mentions a type parameter of the class or method,
    /// i.e. whether method-level rows can take part in inferring the instantiation.
    /// </summary>
    private static bool MethodParametersReferenceTypeParameters(TestMethodMetadata testMethod)
    {
        foreach (var parameter in testMethod.MethodSymbol.Parameters)
        {
            if (ContainsTypeParameter(parameter.Type))
            {
                return true;
            }
        }

        return false;

        static bool ContainsTypeParameter(ITypeSymbol type) => type switch
        {
            ITypeParameterSymbol => true,
            IArrayTypeSymbol array => ContainsTypeParameter(array.ElementType),
            IPointerTypeSymbol pointer => ContainsTypeParameter(pointer.PointedAtType),
            INamedTypeSymbol named => named.TypeArguments.Any(ContainsTypeParameter)
                || named.ContainingType is { } containing && ContainsTypeParameter(containing),
            _ => false,
        };
    }

    // A null path means the builder already holds this method's file path.
    private static void WriteSourceLocationArguments(CodeWriter writer, string? filePath, int lineNumber,
        int startColumnNumber, int endLineNumber, int endColumnNumber)
    {
        if (filePath != null)
        {
            writer.AppendLine($"filePath: {SymbolDisplay.FormatLiteral(filePath, quote: true)},");
        }
        writer.AppendLine($"lineNumber: {lineNumber.ToString(CultureInfo.InvariantCulture)},");
        if (startColumnNumber != 0)
        {
            writer.AppendLine($"startColumnNumber: {startColumnNumber.ToString(CultureInfo.InvariantCulture)},");
        }
        if (endLineNumber != 0)
        {
            writer.AppendLine($"endLineNumber: {endLineNumber.ToString(CultureInfo.InvariantCulture)},");
        }
        if (endColumnNumber != 0)
        {
            writer.AppendLine($"endColumnNumber: {endColumnNumber.ToString(CultureInfo.InvariantCulture)},");
        }
    }

    private static void GenerateDataSourceAttribute(CodeWriter writer, CompilationContext compilationContext, AttributeData attr, IMethodSymbol? methodSymbol, INamedTypeSymbol typeSymbol, bool? keepSingleElementTupleWhole = null)
    {
        var attrClass = attr.AttributeClass;
        if (attrClass == null)
        {
            return;
        }

        var attrName = attrClass.GloballyQualifiedNonGeneric();

        // InstanceMethodDataSourceAttribute derives from MethodDataSourceAttribute and needs the
        // same generated factory; without one, Native AOT falls back to a reflection lookup that
        // finds no trimmed field or property metadata (#7225).
        if (attrName is "global::TUnit.Core.MethodDataSourceAttribute" or InstanceMethodDataSourceAttributeName)
        {
            GenerateMethodDataSourceAttribute(writer, attr, typeSymbol, methodSymbol, compilationContext.Compilation, keepSingleElementTupleWhole);
        }
        else if (attrName == "global::TUnit.Core.ArgumentsAttribute")
        {
            try
            {
                GenerateArgumentsAttributeWithParameterTypes(writer, compilationContext, attr, methodSymbol);
            }
            catch
            {
                // Fall back to default behavior if parameter type matching fails
                compilationContext.AttributeWriter.WriteAttribute(writer, attr);
                writer.AppendLine(",");
            }
        }
        else if (compilationContext.GetRowMetadataReader(attrClass) is { } rowMetadataReader)
        {
            // The engine reads these properties by name; a typed read keeps working when the trimmer drops
            // the getters that nothing else calls (#7782).
            writer.Append("global::TUnit.Core.Helpers.DataSourceRowMetadataReaders.Register(");
            compilationContext.AttributeWriter.WriteAttribute(writer, attr);
            writer.AppendLine($", {rowMetadataReader}),");
        }
        else if (DataSourceAttributeHelper.IsMethodSource(attrClass) && DataSourceAttributeHelper.CanReadMethodSourceArguments(attr))
        {
            // A custom attribute that only forwards its arguments to a built-in method source keeps its own type
            // and gets the same generated factory. Without one its reflection fallback reads the test class from
            // metadata, which is the open generic definition for a generic class (#7654).
            GenerateMethodDataSourceAttribute(writer, attr, typeSymbol, methodSymbol, compilationContext.Compilation, keepSingleElementTupleWhole, isCustomDerived: true);
        }
        else
        {
            compilationContext.AttributeWriter.WriteAttribute(writer, attr);
            writer.AppendLine(",");
        }
    }

    private static void GenerateArgumentsAttributeWithParameterTypes(CodeWriter writer, CompilationContext compilationContext, AttributeData attr, IMethodSymbol? methodSymbol)
    {
        var compilation = compilationContext.Compilation;

        if (attr.AttributeClass == null)
        {
            return;
        }

        var attrTypeName = attr.AttributeClass.GloballyQualified();
        // Generic Arguments attributes must retain their own constructor argument types.
        var targetParameters = attr.AttributeClass.IsGenericType
            ? ImmutableArray<IParameterSymbol>.Empty
            : methodSymbol?.Parameters ?? ImmutableArray<IParameterSymbol>.Empty;

        // The application syntax is null for metadata references. For CompilationReferences to other
        // projects (IDE workspaces) it exists but lives in a tree this compilation does not own: its source
        // text is still usable for literal extraction, but only a tree in this compilation can provide the
        // semantic model needed to fully qualify identifiers.
        var attributeSyntax = attr.GetApplicationSyntax(compilation, out var syntaxIsInCompilation);
        var semanticModel = attributeSyntax is not null && syntaxIsInCompilation
            ? compilationContext.AttributeWriter.GetSemanticModel(attributeSyntax.SyntaxTree)
            : null;

        if (semanticModel is null)
        {
            GenerateArgumentsAttributeFromTypedConstants(writer, attrTypeName, attr, targetParameters, attributeSyntax, compilation);
            return;
        }

        // Get the argument expressions from syntax
        var argumentList = attributeSyntax!.ArgumentList;
        if (argumentList == null || argumentList.Arguments.Count == 0)
        {
            writer.AppendLine($"new {attrTypeName}(),");
            return;
        }

        writer.Append($"new {attrTypeName}(");

        // Only process positional arguments (exclude named arguments)
        var positionalArgs = argumentList.Arguments.Where(a => a.NameEquals == null).ToArray();
        for (var i = 0; i < positionalArgs.Length; i++)
        {
            var argumentSyntax = positionalArgs[i];
            var expression = argumentSyntax.Expression;

            // Get target parameter type
            var targetParameterType = i < targetParameters.Length
                ? targetParameters[i].Type
                : null;

            // Preserve exact decimal digits only for supported numeric literal syntax.
            // Keep other expressions on the runtime conversion path, including floating-point
            // and string constants, so they behave identically to reflection discovery.
            if (targetParameterType?.SpecialType == SpecialType.System_Decimal
                && TryGetDecimalLiteralText(expression, methodSymbol?.MethodKind == MethodKind.Constructor, out var decimalLiteral))
            {
                writer.Append(decimalLiteral);
            }
            else
            {
                // For other types (including strings and nulls), rewrite with fully qualified names
                var fullyQualifiedExpression = expression.Accept(new FullyQualifiedWithGlobalPrefixRewriter(semanticModel))!;
                writer.Append(fullyQualifiedExpression.ToFullString());
            }

            if (i < positionalArgs.Length - 1)
            {
                writer.Append(", ");
            }
        }

        writer.Append(")");

        // Handle named arguments (like Skip property)
        var namedArgs = argumentList.Arguments.Where(a => a.NameEquals != null).ToArray();
        if (namedArgs.Length > 0)
        {
            writer.AppendLine();
            writer.AppendLine("{");
            writer.Indent();

            for (var i = 0; i < namedArgs.Length; i++)
            {
                var namedArg = namedArgs[i];
                var propertyName = namedArg.NameEquals!.Name.ToString();
                var fullyQualifiedExpression = namedArg.Expression.Accept(new FullyQualifiedWithGlobalPrefixRewriter(semanticModel))!;
                writer.Append($"{propertyName} = {fullyQualifiedExpression.ToFullString()}");

                if (i < namedArgs.Length - 1)
                {
                    writer.AppendLine(",");
                }
            }

            writer.AppendLine();
            writer.Unindent();
            writer.AppendLine("},");
        }
        else
        {
            writer.AppendLine(",");
        }
    }

    /// <summary>
    /// Emits an <c>[Arguments]</c> attribute from its <see cref="TypedConstant"/>s, mirroring the object
    /// initializer shape of the syntax-based path. Used when the attribute has no syntax (metadata
    /// reference) or when its syntax belongs to another compilation (IDE project reference).
    /// </summary>
    /// <param name="foreignSyntax">
    /// The application syntax when it exists in another compilation. Numeric literals passed to
    /// <see cref="decimal"/> parameters keep their source text so precision matches same-project
    /// generation; everything else is formatted from the typed constants.
    /// </param>
    private static void GenerateArgumentsAttributeFromTypedConstants(
        CodeWriter writer,
        string attrTypeName,
        AttributeData attr,
        ImmutableArray<IParameterSymbol> testMethodParameters,
        AttributeSyntax? foreignSyntax,
        Compilation compilation)
    {
        // Build into a local buffer so a formatting failure part-way through leaves the shared writer
        // untouched; the caller's catch block then appends its own fallback to a clean line.
        var buffer = new CodeWriter(includeHeader: false);

        WriteArgumentsAttributeFromTypedConstants(buffer, attrTypeName, attr, testMethodParameters, foreignSyntax, compilation);

        writer.AppendRaw(buffer.ToString());
    }

    private static void WriteArgumentsAttributeFromTypedConstants(
        CodeWriter writer,
        string attrTypeName,
        AttributeData attr,
        ImmutableArray<IParameterSymbol> testMethodParameters,
        AttributeSyntax? foreignSyntax,
        Compilation compilation)
    {
        var formatter = new TypedConstantFormatter(compilation);

        writer.Append($"new {attrTypeName}(");

        // Only the non-generic params object[] attribute stores the entire row in one array.
        // An Arguments<T[]> attribute stores an array as its single row value.
        var isParamsRow = attr.AttributeClass is { IsGenericType: false };
        if (isParamsRow && attr.ConstructorArguments is [{ Kind: TypedConstantKind.Array, IsNull: true }])
        {
            // [Arguments(null)] binds null to the params array itself; the constructor turns it into [null].
            writer.Append("null");
        }
        else
        {
            var values = isParamsRow && attr.ConstructorArguments is [{ Kind: TypedConstantKind.Array } array]
                ? array.Values
                : attr.ConstructorArguments;

            // Source text can only be trusted when the syntax arguments line up 1:1 with the values,
            // i.e. the params-expanded form. [Arguments(new object[] { ... })] has one syntax argument
            // for many values and must use the typed constants.
            var positionalSyntax = foreignSyntax?.ArgumentList?.Arguments
                .Where(a => a.NameEquals is null)
                .ToArray();
            var syntaxAligned = positionalSyntax is not null && positionalSyntax.Length == values.Length;

            // A lone array row value is one argument. Emitted bare, a reference-type array such as
            // string[] would bind as the params object[] itself and spread into several row values.
            if (isParamsRow && values is [{ Kind: TypedConstantKind.Array, IsNull: false }])
            {
                writer.Append("(object)");
            }

            for (var i = 0; i < values.Length; i++)
            {
                var targetType = i < testMethodParameters.Length ? testMethodParameters[i].Type : null;

                if (syntaxAligned
                    && targetType?.SpecialType == SpecialType.System_Decimal
                    && TryGetDecimalLiteralText(positionalSyntax![i].Expression, testMethodParameters[i].ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor }, out var decimalLiteral))
                {
                    writer.Append(decimalLiteral);
                }
                else
                {
                    // Class row conversions belong to CastHelper at binding time. Formatting
                    // against the constructor type can truncate floating values or alter rounding.
                    var isConstructorArgument = i < testMethodParameters.Length
                        && testMethodParameters[i].ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor };
                    writer.Append(formatter.FormatForCode(values[i], isConstructorArgument ? null : targetType));
                }

                if (i < values.Length - 1)
                {
                    writer.Append(", ");
                }
            }
        }

        writer.Append(")");

        // Named arguments (Skip, DisplayName, Categories, SkipIfEmpty, ...)
        var namedArguments = attr.NamedArguments;
        if (namedArguments.Length > 0)
        {
            writer.AppendLine();
            writer.AppendLine("{");
            writer.Indent();

            for (var i = 0; i < namedArguments.Length; i++)
            {
                var namedArgument = namedArguments[i];
                writer.Append($"{namedArgument.Key} = {TypedConstantParser.GetRawTypedConstantValue(namedArgument.Value)}");

                if (i < namedArguments.Length - 1)
                {
                    writer.AppendLine(",");
                }
            }

            writer.AppendLine();
            writer.Unindent();
            writer.AppendLine("},");
        }
        else
        {
            writer.AppendLine(",");
        }
    }

    /// <summary>
    /// Extracts a numeric literal (optionally signed) as a <see cref="decimal"/> literal with the
    /// <c>m</c> suffix, keeping the exact digits from source. Only forms that C# allows for decimal
    /// literals qualify: plain digits with optional separators, fraction, exponent and a real suffix
    /// (<c>d</c>/<c>f</c>/<c>m</c>). Hex and binary prefixes and integral suffixes (<c>L</c>, <c>U</c>,
    /// <c>UL</c>) have no decimal form and must be formatted from their typed constant instead.
    /// Constructor arguments additionally retain floating-point values for reflection-compatible conversion.
    /// </summary>
    private static bool TryGetDecimalLiteralText(ExpressionSyntax expression, bool isConstructorArgument, out string decimalLiteral)
    {
        decimalLiteral = string.Empty;
        var sign = string.Empty;

        if (expression is PrefixUnaryExpressionSyntax unary)
        {
            if (unary.IsKind(SyntaxKind.UnaryMinusExpression))
            {
                sign = "-";
            }
            else if (!unary.IsKind(SyntaxKind.UnaryPlusExpression))
            {
                return false;
            }

            expression = unary.Operand;
        }

        if (expression is not LiteralExpressionSyntax literal || !literal.IsKind(SyntaxKind.NumericLiteralExpression))
        {
            return false;
        }

        // Class rows must retain the rounded attribute value that reflection converts at runtime.
        // Method rows retain their established exact-decimal literal behavior.
        if (isConstructorArgument && literal.Token.Value is double or float)
        {
            return false;
        }

        var token = literal.Token.Text;

        if (token.Length > 1 && token[0] == '0' && (token[1] is 'x' or 'X' or 'b' or 'B'))
        {
            return false;
        }

        if (token.Length > 0 && (token[token.Length - 1] is 'd' or 'D' or 'f' or 'F' or 'm' or 'M'))
        {
            token = token.Substring(0, token.Length - 1);
        }

        // Anything other than a digit left at the end is an integral suffix (L, U, UL, ...).
        if (token.Length == 0 || !char.IsDigit(token[token.Length - 1]))
        {
            return false;
        }

        decimalLiteral = $"{sign}{token}m";
        return true;
    }

    private static void GenerateMethodDataSourceAttribute(CodeWriter writer, AttributeData attr, INamedTypeSymbol typeSymbol, IMethodSymbol? methodSymbol, Compilation compilation, bool? keepSingleElementTupleWhole, bool isCustomDerived = false)
    {
        // Extract method name and target type
        string? methodName = null;
        ITypeSymbol? targetType = null;

        if (attr.ConstructorArguments is
            [
                { Value: ITypeSymbol } _, _, ..
            ])
        {
            // MethodDataSource(Type, string) overload
            targetType = (ITypeSymbol?)attr.ConstructorArguments[0].Value;
            methodName = attr.ConstructorArguments[1].Value.ToInvariantString();
        }
        else if (attr.ConstructorArguments.Length >= 1)
        {
            // MethodDataSource(string) overload
            methodName = attr.ConstructorArguments[0].Value.ToInvariantString();

            // Check for MethodDataSource<T> generic variant - extract T from type arguments
            if (attr.AttributeClass is { IsGenericType: true })
            {
                targetType = attr.AttributeClass.TypeArguments[0];
            }
            else
            {
                targetType = typeSymbol;
            }
        }

        if (string.IsNullOrEmpty(methodName))
        {
            writer.AppendLine("// Error: No method name in MethodDataSourceAttribute");
            return;
        }

        if (targetType == null)
        {
            writer.AppendLine("// Error: No target type for MethodDataSourceAttribute");
            return;
        }

        // Find the data source method, property, or field. Generic type inference reads the same
        // member (see InferTypesFromMethodDataSource), so the generated factory and the closed
        // test method always agree on the row type.
        var dataSourceMember = ResolveMethodDataSourceMember(targetType, methodName!, attr, compilation);
        var dataSourceMethod = dataSourceMember as IMethodSymbol;
        var dataSourceProperty = dataSourceMember as IPropertySymbol;
        var dataSourceField = dataSourceMember as IFieldSymbol;

        if (dataSourceMember == null
            || (dataSourceMethod == null && dataSourceProperty == null && dataSourceField == null)
            || !CanReadDataSourceMember(dataSourceMember, compilation))
        {
            // Still generate the attribute even if method not found - it will fail at runtime with proper error
            // Use CodeGenerationHelpers to properly handle any generics on the attribute
            var generatedCode = CodeGenerationHelpers.GenerateAttributeInstantiation(attr);
            writer.AppendLine($"{generatedCode},");
            return;
        }

        // Generate the attribute with factory
        // We need to manually construct this to properly add the Factory property

        // Determine if the data source is static or instance-based
        var isStatic = dataSourceMethod?.IsStatic ?? dataSourceProperty?.GetMethod?.IsStatic ?? dataSourceField?.IsStatic ?? true;

        // InstanceMethodDataSourceAttribute means "use the test class instance". If the
        // attribute explicitly targets a separate provider type, create that provider in
        // the generated factory instead of asking the engine for the test instance.
        var usesTestClassInstance = !isStatic && CanUseTestClassInstance(typeSymbol, targetType);
        var canGenerateFactory = isStatic || usesTestClassInstance || CanCreateProviderInstance(targetType);

        // Keep a declared [InstanceMethodDataSource] as one even when its member is static, so the
        // engine still sees IAccessesInstanceData as it does in reflection mode.
        var isDeclaredInstanceAttribute = isCustomDerived
            ? DataSourceAttributeHelper.IsOrInheritsBuiltIn(attr.AttributeClass, "InstanceMethodDataSourceAttribute")
            : attr.AttributeClass?.GloballyQualifiedNonGeneric() == InstanceMethodDataSourceAttributeName;

        // A custom attribute cannot be swapped for InstanceMethodDataSourceAttribute, so the engine only
        // supplies the test class instance when the custom type already is one.
        if (isCustomDerived && usesTestClassInstance && !isDeclaredInstanceAttribute)
        {
            canGenerateFactory = false;
        }

        if (!canGenerateFactory)
        {
            var generatedCode = CodeGenerationHelpers.GenerateAttributeInstantiation(attr);
            writer.AppendLine($"{generatedCode},");
            return;
        }

        var attrTypeName = usesTestClassInstance || isDeclaredInstanceAttribute
            ? InstanceMethodDataSourceAttributeName
            : "global::TUnit.Core.MethodDataSourceAttribute";

        if (isCustomDerived)
        {
            // Construct the custom attribute as declared; CanReadMethodSourceArguments proved that its
            // constructor arguments are the built-in constructor's and its named arguments built-in options.
            var constructorArguments = attr.ConstructorArguments.Select(argument => TypedConstantParser.GetRawTypedConstantValue(argument));
            writer.AppendLine($"new {attr.AttributeClass!.GloballyQualified()}({string.Join(", ", constructorArguments)})");
        }
        else if (attr.ConstructorArguments is
            [
                { Value: ITypeSymbol typeArg } _, _, ..
            ])
        {
            // MethodDataSource(Type, string) constructor - only available on MethodDataSourceAttribute
            // For instance data sources, we still use the same constructor signature
            writer.AppendLine($"new {attrTypeName}(typeof({typeArg.GloballyQualified()}), \"{methodName}\")");
        }
        else if (attr.AttributeClass is { IsGenericType: true } && !isStatic && !usesTestClassInstance)
        {
            writer.AppendLine($"new {attrTypeName}(typeof({targetType.GloballyQualified()}), \"{methodName}\")");
        }
        else
        {
            // MethodDataSource(string) constructor — ClassProvidingDataSource is intentionally null here
            // because the Factory delegate (set below) already encodes the correct target type directly.
            // The runtime attribute only needs ClassProvidingDataSource for reflection-based lookup.
            writer.AppendLine($"new {attrTypeName}(\"{methodName}\")");
        }
        writer.AppendLine("{");
        writer.Indent();

        // Check if the attribute has Arguments property set
        var argumentsProperty = attr.NamedArguments.FirstOrDefault(x => x.Key == "Arguments");
        var hasArguments = argumentsProperty is { Key: not null, Value.IsNull: false };

        // Copy over any Arguments property if present
        if (hasArguments)
        {
            writer.Append("Arguments = ");
            WriteTypedConstant(writer, argumentsProperty.Value);
            writer.AppendLine(",");
        }

        // Copy over DeferEnumeration if set so the test is enumerated at runtime instead of discovery.
        // The hand-built initializer above only copies the named args it knows about, so this must be
        // threaded explicitly (unlike the method-not-found path which round-trips all named arguments).
        var deferProperty = attr.NamedArguments.FirstOrDefault(x => x.Key == "DeferEnumeration");
        if (deferProperty is { Key: not null, Value.IsNull: false } && deferProperty.Value.Value is true)
        {
            writer.AppendLine("DeferEnumeration = true,");
        }

        // Same for SkipIfEmpty: without it an empty source yields no test at all instead of a
        // skipped one, unlike reflection mode which reads the attribute as declared.
        var skipIfEmptyProperty = attr.NamedArguments.FirstOrDefault(x => x.Key == "SkipIfEmpty");
        if (skipIfEmptyProperty is { Key: not null, Value.IsNull: false } && skipIfEmptyProperty.Value.Value is true)
        {
            writer.AppendLine("SkipIfEmpty = true,");
        }

        // Set the Factory property as a single expression calling a shared TUnit.Core helper.
        // The helper holds the (previously inlined) async iterator body, so each call site avoids
        // a per-data-source compiler-generated state machine class (#6227). Only the per-test-unique
        // invocation is emitted, as a static lambda.
        writer.Append("Factory = static dataGeneratorMetadata => ");
        keepSingleElementTupleWhole ??= HasSingleElementTupleParameter(methodSymbol?.Parameters ?? ImmutableArray<IParameterSymbol>.Empty);
        EmitDataSourceFactoryInvocation(writer, dataSourceMember, targetType, usesTestClassInstance, hasArguments ? argumentsProperty.Value : (TypedConstant?)null, compilation, isDeclaredInstanceAttribute, keepSingleElementTupleWhole.Value);
        writer.AppendLine(",");

        writer.Unindent();
        writer.AppendLine("},");
    }

    private static bool HasSingleElementTupleParameter(IEnumerable<IParameterSymbol> parameters)
    {
        ITypeSymbol? dataType = null;
        foreach (var parameter in parameters)
        {
            if (parameter.Type.IsCancellationToken())
            {
                continue;
            }

            if (dataType is not null)
            {
                return false;
            }

            dataType = parameter.Type;
        }

        return dataType is INamedTypeSymbol { IsTupleType: true, TupleElements.Length: 1 };
    }

    /// <summary>
    /// Emits a call to a <c>TUnit.Core.Helpers.DataSourceFactories</c> helper, passing the
    /// data source member invocation as a static lambda. The helper is selected from the
    /// member's declared return type (mirroring the previous inline-iterator branch order)
    /// and whether the member is static or instance-based.
    /// </summary>
    private static void EmitDataSourceFactoryInvocation(CodeWriter writer, ISymbol dataSourceMember, ITypeSymbol targetType, bool usesTestClassInstance, TypedConstant? arguments, Compilation compilation, bool decidesRowsFromRuntimeValue, bool keepSingleElementTupleWhole)
    {
        var dataSourceMethod = dataSourceMember as IMethodSymbol;

        var returnType = dataSourceMember switch
        {
            IMethodSymbol method => method.ReturnType,
            IPropertySymbol property => property.Type,
            _ => ((IFieldSymbol)dataSourceMember).Type
        };
        var isStatic = dataSourceMember.IsStatic;
        var fullyQualifiedType = targetType.GloballyQualified();

        // Non-generic tasks have no T for the typed task helpers. Read them through the same
        // runtime-value path as reflection mode, preserving its existing row semantics.
        var isNonGenericTask = returnType is INamedTypeSymbol { Arity: 0 }
            && (IsTask(returnType) || IsValueTask(returnType));
        string kind;
        if (isNonGenericTask)
        {
            kind = "Value";
        }
        else if (IsAsyncEnumerable(returnType))
        {
            kind = "AsyncEnumerable";
        }
        else if (IsValueTask(returnType))
        {
            kind = "ValueTask";
        }
        else if (IsTask(returnType))
        {
            kind = "Task";
        }
        else if (IsEnumerable(returnType))
        {
            kind = "Enumerable";
        }
        else
        {
            kind = "Value";
        }

        var helper = isStatic || !usesTestClassInstance
            ? $"global::TUnit.Core.Helpers.DataSourceFactories.From{kind}"
            : $"global::TUnit.Core.Helpers.DataSourceFactories.FromInstance{kind}";

        // A method with parameters goes through BuildDataSourceCallArguments even without Arguments, so a
        // CancellationToken or optional parameter is filled in as reflection mode's BuildInvokeArgs does.
        var hasArguments = dataSourceMethod is { Parameters.Length: > 0 };

        // A method declared on a base type is called through that type: on the target type, C# overload
        // resolution drops a base overload whenever a derived one is applicable, so it could call another
        // overload than the one ResolveMethodDataSourceMember chose (https://github.com/thomhurst/TUnit/issues/7202).
        // An override counts as declared where its virtual method is, so it is called through that type and
        // dispatches to the override at run time.
        var declaringMethod = dataSourceMethod;
        while (declaringMethod?.OverriddenMethod is { } overridden)
        {
            declaringMethod = overridden;
        }

        var callsThroughDeclaringType = declaringMethod != null && IsShadowedOnTargetType(declaringMethod, targetType);
        var receiverType = callsThroughDeclaringType
            ? declaringMethod!.ContainingType.GloballyQualified()
            : fullyQualifiedType;

        // An override called through its base declaration binds to that declaration at compile time, so C# would
        // take the base's parameter names and defaults and its (possibly wider) return type. Reflection invokes the
        // override itself, so the override's defaults are passed explicitly and its return type is restored.
        var overrideBoundToBase = callsThroughDeclaringType
            && !SymbolEqualityComparer.Default.Equals(declaringMethod, dataSourceMethod)
            ? declaringMethod
            : null;
        var receiver = isStatic
            ? receiverType
            : usesTestClassInstance
                ? $"(({receiverType})instance)"
                : receiverType == fullyQualifiedType
                    ? $"new {fullyQualifiedType}()"
                    : $"(({receiverType})new {fullyQualifiedType}())";
        var lambdaHeader = usesTestClassInstance ? "static instance =>" : "static () =>";
        // All helpers need parameter types to keep a tuple row whole when the test takes a single tuple.
        // Otherwise a one-element tuple holding null becomes indistinguishable from a null argument.
        const string metadataArgument = "dataGeneratorMetadata, ";

        // A declared type such as object does not say whether the value is one row or many. Reflection mode, and the
        // attribute's reflection fallback that read every field and every private or protected property before the
        // generator could, decide from the runtime value, so these factories hand the value to that same logic
        // instead of FromValue. So do accessible properties and methods of [MethodDataSource] whose declared type
        // could hold a collection at run time, such as object (https://github.com/thomhurst/TUnit/issues/7178); one whose
        // type rules that out keeps FromValue. [InstanceMethodDataSource] had no generated factory before #7225, so
        // every member it names keeps the runtime-value behavior it always had.
        var isAccessibleMember = IsAccessibleDataSourceMember(dataSourceMember, compilation);
        if (kind == "Value" && (isNonGenericTask || decidesRowsFromRuntimeValue || dataSourceMember is IFieldSymbol || !isAccessibleMember
                || CanHoldRuntimeRowShape(returnType)))
        {
            helper = isStatic || !usesTestClassInstance
                ? "global::TUnit.Core.Helpers.DataSourceFactories.FromRuntimeValue"
                : "global::TUnit.Core.Helpers.DataSourceFactories.FromInstanceRuntimeValue";
        }

        // [InstanceMethodDataSource] read its member by reflection before #7225, and that path, still used in
        // reflection mode, treats a null value as a source with no rows, so SkipIfEmpty skips the test. The factory
        // helpers would turn null into one row holding null, so a null value becomes an empty source here. A null Task or
        // IAsyncEnumerable needs no guard: FromTask and FromAsyncEnumerable already read it as a source with no rows.
        var nullAsEmpty = decidesRowsFromRuntimeValue && (kind is "Value" or "Enumerable")
            ? " ?? global::System.Array.Empty<object>()"
            : "";

        if (!isAccessibleMember)
        {
            var target = isStatic ? "null" : usesTestClassInstance ? "instance" : $"new {fullyQualifiedType}()";
            var read = BuildReflectionDataSourceRead(dataSourceMember, target);
            var cast = kind is "Value" or "Enumerable" ? "" : $"({returnType.GloballyQualified()})";
            writer.Append($"{helper}({metadataArgument}{lambdaHeader} {cast}{read}{nullAsEmpty})");
            return;
        }

        string memberAccess;
        if (dataSourceMethod != null)
        {
            memberAccess = hasArguments
                ? $"{IdentifierHelper.Escape(dataSourceMethod.Name)}({BuildDataSourceCallArguments(dataSourceMethod, arguments ?? default, compilation, overrideBoundToBase)})"
                : $"{IdentifierHelper.Escape(dataSourceMethod.Name)}()";
        }
        else
        {
            memberAccess = IdentifierHelper.Escape(dataSourceMember.Name);
        }

        var call = $"{receiver}.{memberAccess}";
        if (overrideBoundToBase != null
            && !SymbolEqualityComparer.Default.Equals(overrideBoundToBase.ReturnType, dataSourceMethod!.ReturnType))
        {
            // A covariant override returns a narrower type than its base declaration, and the helper chosen
            // from it (FromTask<T>, say) needs that type
            call = $"(({dataSourceMethod.ReturnType.GloballyQualified()}){call})";
        }

        if (hasArguments)
        {
            writer.AppendLine($"{helper}({metadataArgument}{lambdaHeader}");
            writer.AppendLine("{");
            writer.Indent();
            writer.Append("var arguments = ");
            if (arguments is { } suppliedArguments)
            {
                WriteTypedConstant(writer, suppliedArguments);
            }
            else
            {
                writer.Append("global::System.Array.Empty<object?>()");
            }
            writer.AppendLine(";");
            writer.AppendLine(nullAsEmpty.Length == 0 ? $"return {call};" : $"return (object?){call}{nullAsEmpty};");
            writer.Unindent();
            writer.Append("})");
        }
        else
        {
            writer.Append(nullAsEmpty.Length == 0
                ? $"{helper}({metadataArgument}{lambdaHeader} {call})"
                : $"{helper}({metadataArgument}{lambdaHeader} (object?){call}{nullAsEmpty})");
        }
    }

    /// <summary>
    /// Whether a value of a non-enumerable declared type could still be an enumerable or a task at run time,
    /// which reflection mode reads as several rows or awaits: <c>object</c>, an interface, a type parameter or
    /// any other class that is not sealed. A struct, a sealed class or a <c>System.Tuple</c> fixes the value as a
    /// single row; the tuple keeps FromValue's tuple binding.
    /// </summary>
    private static bool CanHoldRuntimeRowShape(ITypeSymbol type)
        => type switch
        {
            ITypeParameterSymbol => true,
            { TypeKind: TypeKind.Interface or TypeKind.Dynamic } => true,
            INamedTypeSymbol { IsGenericType: true, Name: "Tuple", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } => false,
            { TypeKind: TypeKind.Class, IsSealed: false } => true,
            _ => false
        };

    /// <summary>
    /// Builds the complete reflection read for an inaccessible data source member. Constant
    /// declaring types, names and binding flags let trimming and Native AOT preserve the member.
    /// </summary>
    private static string BuildReflectionDataSourceRead(ISymbol dataSourceMember, string target)
    {
        var bindingFlags = (dataSourceMember.IsStatic ? "global::System.Reflection.BindingFlags.Static" : "global::System.Reflection.BindingFlags.Instance")
            + " | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.DeclaredOnly";
        // CanReadDataSourceMember only lets a parameterless, non-generic method through, so it is looked up with no
        // parameter types, which also picks it out from any overloads. A parameterless generic overload of the same
        // name would match that lookup too and make it ambiguous, so then the methods are filtered instead, without
        // the genericParameterCount overload of GetMethod that .NET Framework and .NET Standard 2.0 lack.
        var hasGenericParameterlessOverload = dataSourceMember is IMethodSymbol
            && dataSourceMember.ContainingType.GetMembers(dataSourceMember.Name)
                .Any(static m => m is IMethodSymbol { IsGenericMethod: true, Parameters.Length: 0 });
        var declaringType = $"typeof({dataSourceMember.ContainingType.GloballyQualified()})";
        return dataSourceMember switch
        {
            IFieldSymbol => $"{declaringType}.GetField(\"{dataSourceMember.Name}\", {bindingFlags})!.GetValue({target})",
            IPropertySymbol => $"{declaringType}.GetProperty(\"{dataSourceMember.Name}\", {bindingFlags})!.GetValue({target})",
            _ when hasGenericParameterlessOverload => $"global::System.Array.Find({declaringType}.GetMethods({bindingFlags}), static m => m.Name == \"{dataSourceMember.Name}\" && !m.IsGenericMethodDefinition && m.GetParameters().Length == 0)!.Invoke({target}, null)",
            _ => $"{declaringType}.GetMethod(\"{dataSourceMember.Name}\", {bindingFlags}, null, global::System.Type.EmptyTypes, null)!.Invoke({target}, null)"
        };
    }

    /// <summary>
    /// Whether a call on <paramref name="targetType"/> might not reach <paramref name="declaringMethod"/>, a method that
    /// is not an override: some type from the target type down to, but excluding, the method's declaring type
    /// declares a member of that name other than an override. C# overload resolution then removes the base methods
    /// once that member applies, so the call must go through the declaring type.
    /// </summary>
    private static bool IsShadowedOnTargetType(IMethodSymbol declaringMethod, ITypeSymbol targetType)
    {
        for (var type = targetType; type is not null; type = type.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(type, declaringMethod.ContainingType))
            {
                return false;
            }

            foreach (var member in type.GetMembers(declaringMethod.Name))
            {
                if (!member.IsOverride)
                {
                    return true;
                }
            }
        }

        // Not reached for a member ResolveMethodDataSourceMember found on the target type's hierarchy; keep the
        // target type as the receiver, as before
        return false;
    }

    /// <summary>
    /// Whether the generated class can read the data source member directly: the member, and a property's getter,
    /// are accessible from the test assembly, so not private or protected.
    /// </summary>
    private static bool IsAccessibleDataSourceMember(ISymbol member, Compilation compilation)
    {
        return compilation.IsSymbolAccessibleWithin(member, compilation.Assembly)
            && (member is not IPropertySymbol property
                || (property.GetMethod is { } getter && compilation.IsSymbolAccessibleWithin(getter, compilation.Assembly)));
    }

    /// <summary>
    /// Whether a generated factory can read the data source member, directly or, for a private or protected member,
    /// by reflection on its declaring type. That needs a declaring type that the generated class can name without
    /// type parameters, a getter for a property, a method that returns a value and has no parameters or type parameters, and a member type it
    /// can name when the factory casts the value. Otherwise the attribute keeps its reflection fallback.
    /// </summary>
    private static bool CanReadDataSourceMember(ISymbol member, Compilation compilation)
    {
        // A void method has no value to read. TUnit0011 reports it only for [MethodDataSource], so for
        // [InstanceMethodDataSource] the attribute's reflection fallback reports it rather than generated code that does not compile.
        if (member is IPropertySymbol { GetMethod: null } or IPropertySymbol { IsIndexer: true } or IMethodSymbol { ReturnsVoid: true })
        {
            return false;
        }

        if (IsAccessibleDataSourceMember(member, compilation))
        {
            return true;
        }

        if (member is IMethodSymbol { Parameters.Length: > 0 } or IMethodSymbol { IsGenericMethod: true })
        {
            return false;
        }

        // EmitDataSourceFactoryInvocation casts the value for the async helpers, which take a typed delegate
        var memberType = member switch
        {
            IPropertySymbol property => property.Type,
            IMethodSymbol method => method.ReturnType,
            _ => ((IFieldSymbol)member).Type
        };
        var castsValue = IsAsyncEnumerable(memberType) || IsValueTask(memberType) || IsTask(memberType);
        return compilation.IsSymbolAccessibleWithin(member.ContainingType, compilation.Assembly)
            && !CodeGenerationHelpers.ContainsTypeParameter(member.ContainingType)
            && (!castsValue || compilation.IsSymbolAccessibleWithin(memberType, compilation.Assembly));
    }

    private static bool IsAsyncEnumerable(ITypeSymbol type)
    {
        return InterfaceHelper.IsAsyncEnumerable(type);
    }

    private static bool CanUseTestClassInstance(ITypeSymbol testClassType, ITypeSymbol targetType)
    {
        if (SymbolEqualityComparer.Default.Equals(testClassType, targetType))
        {
            return true;
        }

        for (var baseType = testClassType.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(baseType, targetType))
            {
                return true;
            }
        }

        return targetType.TypeKind == TypeKind.Interface
               && testClassType.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, targetType));
    }

    private static bool CanCreateProviderInstance(ITypeSymbol targetType)
    {
        if (targetType.IsValueType)
        {
            return true;
        }

        if (targetType is not INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false } namedType)
        {
            return false;
        }

        return namedType.InstanceConstructors.Any(ctor =>
            ctor.Parameters.Length == 0
            && ctor.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal);
    }

    private static bool IsValueTask(ITypeSymbol type)
    {
        return type.ToDisplayString().StartsWith("System.Threading.Tasks.ValueTask", StringComparison.Ordinal);
    }

    private static bool IsTask(ITypeSymbol type)
    {
        return type.ToDisplayString().StartsWith("System.Threading.Tasks.Task", StringComparison.Ordinal);
    }

    private static bool IsEnumerable(ITypeSymbol type)
    {
        // Already handles string exclusion
        return InterfaceHelper.IsEnumerable(type);
    }

    private static readonly TypedConstantFormatter TypedConstantLiteralFormatter = new();

    /// <summary>
    /// Writes an attribute argument as a C# expression of the same type, so a boxed value keeps its type:
    /// <c>1.5f</c> stays a <c>float</c> and <c>16L</c> a <c>long</c>, as in the attribute reflection mode reads.
    /// </summary>
    private static void WriteTypedConstant(CodeWriter writer, TypedConstant constant)
    {
        if (constant is { Kind: TypedConstantKind.Array, IsNull: false })
        {
            var elementType = constant.Type is IArrayTypeSymbol arrayType
                ? arrayType.ElementType.GloballyQualified()
                : "object";
            writer.Append($"new {elementType}[] {{ ");
            for (var i = 0; i < constant.Values.Length; i++)
            {
                WriteTypedConstant(writer, constant.Values[i]);
                if (i < constant.Values.Length - 1)
                {
                    writer.Append(", ");
                }
            }
            writer.Append(" }");
            return;
        }

        // No target type: each value is written as its own type, with a literal suffix or cast where needed,
        // and enum values as enum members.
        writer.Append(TypedConstantLiteralFormatter.FormatForCode(constant));
    }

    /// <summary>
    /// Adds the test's token for every CancellationToken parameter of the method that declares
    /// <paramref name="parametersFromArgs"/>. A token declared before the last data parameter goes back
    /// to its declared position; later ones are appended, by name when <paramref name="nameTrailingTokens"/> is set.
    /// </summary>
    private static void AddCancellationTokenArguments(List<InvocationArgument> arguments, IParameterSymbol[] parametersFromArgs, string tokenArgument, bool nameTrailingTokens)
    {
        var lastDataParameter = parametersFromArgs[parametersFromArgs.Length - 1];
        if (lastDataParameter.ContainingSymbol is not IMethodSymbol method)
        {
            return;
        }

        foreach (var parameter in method.Parameters)
        {
            // Check the declared type: a closed T that happens to be CancellationToken is a data parameter.
            if (!parameter.OriginalDefinition.Type.IsCancellationToken())
            {
                continue;
            }

            if (parameter.Ordinal < lastDataParameter.Ordinal)
            {
                InsertLeadingCancellationToken(arguments, parameter.Ordinal, parameter.Name, tokenArgument);
            }
            else
            {
                arguments.Add(new InvocationArgument(tokenArgument, nameTrailingTokens ? parameter.Name : null));
            }
        }
    }

    /// <summary>
    /// Inserts a non-trailing CancellationToken argument at its declared position. When an
    /// argument before that position was omitted or named (an omitted optional before the
    /// trailing array), the token is appended by name instead, which C# allows after named arguments.
    /// </summary>
    private static void InsertLeadingCancellationToken(List<InvocationArgument> arguments, int tokenIndex, string tokenName, string tokenArgument)
    {
        var positional = tokenIndex <= arguments.Count;
        for (var i = 0; positional && i < tokenIndex; i++)
        {
            positional = !arguments[i].IsNamed;
        }

        if (positional)
        {
            arguments.Insert(tokenIndex, new InvocationArgument(tokenArgument));
        }
        else
        {
            arguments.Add(new InvocationArgument(tokenArgument, tokenName));
        }
    }

    // Emit tuple element conversions statically so nested Item tuples remain AOT-safe.
    private static string CastTupleElement(ITypeSymbol type, string value)
        => TupleArgumentHelper.GenerateCastExpression(type, value);

    // Rebuild flattened System.Tuple rows, recursively constructing Rest after the seventh element.
    private static string ConstructReferenceTuple(INamedTypeSymbol type, ref int elementIndex, string argumentsArray = "args")
    {
        var arguments = new List<string>();
        for (var i = 0; i < type.TypeArguments.Length; i++)
        {
            var element = type.TypeArguments[i];
            arguments.Add(i == 7 && element is INamedTypeSymbol rest && IsReferenceTuple(rest)
                ? ConstructReferenceTuple(rest, ref elementIndex, argumentsArray)
                : CastTupleElement(element, $"{argumentsArray}[{(elementIndex++).ToString(CultureInfo.InvariantCulture)}]"));
        }

        return $"new {type.GloballyQualified()}({string.Join(", ", arguments)})";
    }

    private static bool IsReferenceTuple(INamedTypeSymbol type)
    {
        return type is { Name: "Tuple", IsGenericType: true, TypeArguments.Length: >= 1 and <= 8, ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } };
    }

    /// <summary>
    /// Formats the argument list for a method with one data parameter, placing each
    /// CancellationToken at its declared position.
    /// </summary>
    private static string FormatSingleArgumentCall(string argument, bool hasCancellationToken, IParameterSymbol[] parametersFromArgs)
    {
        if (!hasCancellationToken)
        {
            return argument;
        }

        var arguments = new List<InvocationArgument> { new(argument) };
        AddCancellationTokenArguments(arguments, parametersFromArgs, "cancellationToken", nameTrailingTokens: false);
        return string.Join(", ", arguments);
    }

    private static void GenerateConcreteTestInvokerBody(CodeWriter writer, string methodName, TestReturnPattern returnPattern, int cancellationTokenCount, IParameterSymbol[] parametersFromArgs, bool wrapInTryCatch = true)
    {
        var hasCancellationToken = cancellationTokenCount > 0;

        // Wrap entire body in try-catch to handle synchronous exceptions. The class-level
        // __Invoke switch opts out and wraps the whole switch in a single handler instead.
        if (wrapInTryCatch)
        {
            writer.AppendLine("try");
            writer.AppendLine("{");
            writer.Indent();
        }

        // Only declare context if it's needed (when hasCancellationToken is true and there are parameters)
        if (hasCancellationToken && parametersFromArgs.Length > 0)
        {
            writer.AppendLine("var context = global::TUnit.Core.TestContext.Current;");
        }

        // Mutable elements retain their boxes inside one tuple argument until initialization finishes.
        // Reconstruct only at invocation, before the ordinary optional/params binder consumes the row.
        if (parametersFromArgs.Length > 1
            && parametersFromArgs.Skip(1).All(parameter => parameter.IsOptional || parameter.IsParams
                || SymbolEqualityComparer.Default.Equals(parameter, parametersFromArgs[^1]) && parameter.CollectsTrailingArguments())
            && parametersFromArgs[0].Type is INamedTypeSymbol firstTuple
            && (firstTuple.IsTupleType || IsReferenceTuple(firstTuple)))
        {
            writer.AppendLine("if (args.Length == 1 && args[0] is global::System.Collections.Generic.IReadOnlyList<object> && global::TUnit.Core.Helpers.DataSourceHelpers.IsTuple(args[0]))");
            writer.AppendLine("{");
            writer.Indent();
            writer.AppendLine("var __tupleElements = global::TUnit.Core.Helpers.DataSourceHelpers.UnwrapTupleAot(args[0]);");
            string construction;
            if (firstTuple.IsTupleType)
            {
                var elements = firstTuple.TupleElements.Select((element, index) =>
                    TupleArgumentHelper.GenerateCastExpression(element.Type, $"__tupleElements[{index.ToString(CultureInfo.InvariantCulture)}]"));
                construction = firstTuple.TupleElements.Length == 1
                    ? $"new {firstTuple.GloballyQualified()}({string.Join(", ", elements)})"
                    : $"({string.Join(", ", elements)})";
            }
            else
            {
                var index = 0;
                construction = ConstructReferenceTuple(firstTuple, ref index, "__tupleElements");
            }
            writer.AppendLine($"args = new object[] {{ {construction} }};");
            writer.Unindent();
            writer.AppendLine("}");
        }

        // Special case: Single tuple parameter (same as in TestInvoker)
        // If we have exactly one parameter that's a tuple type, we need to handle it specially
        // Generated factories unwrap tuples; instance sources can preserve the whole tuple.
        if (parametersFromArgs is
            [
                { Type: INamedTypeSymbol { IsTupleType: true } singleTupleParam }
            ])
        {
            writer.AppendLine("// Special handling for single tuple parameter");
            // Factories preserve one-element tuple rows, so a matching tuple is the whole row,
            // even when its element is another tuple of the same type. Incompatible singleton
            // containers also need element-wise conversion through the wrapped-row path.
            var unwrappedCheck = singleTupleParam.TupleElements.Length == 1
                ? " && args[0] is not global::System.Runtime.CompilerServices.ITuple { Length: 1 }"
                : "";
            writer.AppendLine($"if (args.Length == {singleTupleParam.TupleElements.Length.ToString(CultureInfo.InvariantCulture)}{unwrappedCheck})");
            writer.AppendLine("{");
            writer.Indent();
            writer.AppendLine("// Arguments are unwrapped tuple elements, reconstruct the tuple");

            // Build tuple reconstruction with proper casting
            var tupleElements = singleTupleParam.TupleElements.Select((elem, i) =>
                TupleArgumentHelper.GenerateCastExpression(elem.Type, $"args[{i.ToString(CultureInfo.InvariantCulture)}]"));
            var tupleConstruction = singleTupleParam.TupleElements.Length == 1
                ? $"new {singleTupleParam.GloballyQualified()}({string.Join(", ", tupleElements)})"
                : $"({string.Join(", ", tupleElements)})";

            var methodCallReconstructed = $"instance.{methodName}({FormatSingleArgumentCall(tupleConstruction, hasCancellationToken, parametersFromArgs)})";
            GenerateReturnHandling(writer, methodCallReconstructed, returnPattern);
            writer.Unindent();
            writer.AppendLine("}");
            writer.AppendLine("else if (args.Length == 1 && global::TUnit.Core.Helpers.DataSourceHelpers.IsTuple(args[0]))");
            writer.AppendLine("{");
            writer.Indent();
            writer.AppendLine("// Rare case: tuple is wrapped as a single argument");
            var methodCallDirect = $"instance.{methodName}({FormatSingleArgumentCall(TupleArgumentHelper.GenerateCastExpression(singleTupleParam, "args[0]"), hasCancellationToken, parametersFromArgs)})";
            GenerateReturnHandling(writer, methodCallDirect, returnPattern);
            writer.Unindent();
            writer.AppendLine("}");
            writer.AppendLine("else");
            writer.AppendLine("{");
            writer.Indent();
            writer.AppendLine($"throw new global::System.ArgumentException($\"Expected {singleTupleParam.TupleElements.Length.ToString(CultureInfo.InvariantCulture)} unwrapped elements or 1 wrapped tuple, but got {{args.Length}} arguments\");");
            writer.Unindent();
            writer.AppendLine("}");
        }
        else if (parametersFromArgs.Length == 0)
        {
            var typedMethodCall = $"instance.{methodName}({string.Join(", ", Enumerable.Repeat("cancellationToken", cancellationTokenCount))})";
            GenerateReturnHandling(writer, typedMethodCall, returnPattern);
        }
        else
        {
            // A generated data source factory unwraps a System.Tuple row into its elements, as it does a value tuple,
            // so rebuild it here. Reflection mode keeps the row whole because it reads the parameter types.
            // Any other argument shape (the whole tuple, null, or an omitted optional) falls through to the
            // argument-count switch below, as it does for every other single parameter.
            var singleReferenceTupleParam = parametersFromArgs is [{ Type: INamedTypeSymbol referenceTupleType }]
                                            && IsReferenceTuple(referenceTupleType)
                                            && GetTupleElementTypes(referenceTupleType) is not null
                ? referenceTupleType
                : null;
            if (singleReferenceTupleParam is not null)
            {
                var arity = GetTupleElementTypes(singleReferenceTupleParam)!.Length;
                writer.AppendLine("// Special handling for single reference tuple parameter");
                if (arity == 1)
                {
                    // Preserve the distinction between a null argument and a tuple containing null,
                    // even when the source's invariant Tuple<T> needs an element conversion.
                    writer.AppendLine($"if (args.Length == 1 && args[0] is not {singleReferenceTupleParam.GloballyQualified()} && global::TUnit.Core.Helpers.DataSourceHelpers.IsTuple(args[0]) && global::TUnit.Core.Helpers.DataSourceHelpers.UnwrapTupleAot(args[0]) is [null])");
                    writer.AppendLine("{");
                    writer.Indent();
                    var nullTuple = $"new {singleReferenceTupleParam.GloballyQualified()}(global::TUnit.Core.Helpers.CastHelper.Cast<{singleReferenceTupleParam.TypeArguments[0].GloballyQualified()}>(null))";
                    GenerateReturnHandling(writer, $"instance.{methodName}({FormatSingleArgumentCall(nullTuple, hasCancellationToken, parametersFromArgs)})", returnPattern);
                    writer.Unindent();
                    writer.AppendLine("}");
                    writer.AppendLine("else");
                }

                // With one element, a lone argument is either that element or the whole tuple (or null), so check it.
                var unwrappedCheck = arity == 1 ? $" && args[0] is not null && args[0] is not {singleReferenceTupleParam.GloballyQualified()}" : "";
                writer.AppendLine($"if (args.Length == {arity.ToString(CultureInfo.InvariantCulture)}{unwrappedCheck})");
                writer.AppendLine("{");
                writer.Indent();
                var elementIndex = 0;
                var tupleConstruction = ConstructReferenceTuple(singleReferenceTupleParam, ref elementIndex);
                GenerateReturnHandling(writer, $"instance.{methodName}({FormatSingleArgumentCall(tupleConstruction, hasCancellationToken, parametersFromArgs)})", returnPattern);
                writer.Unindent();
                writer.AppendLine("}");
                writer.AppendLine("else");
                writer.AppendLine("{");
                writer.Indent();
            }

            // A trailing array parameter (params OR a plain `T[]`) binds like a params array:
            // it accepts any number of remaining arguments collected into the array (issue #6120).
            var lastIndex = parametersFromArgs.Length - 1;
            var hasParams = parametersFromArgs.Length > 0 && parametersFromArgs[lastIndex].CollectsTrailingArguments();

            // Count required parameters (those without default values, excluding CancellationToken
            // and the trailing array/params parameter, which may receive zero arguments).
            var requiredParamCount = parametersFromArgs
                .Where((p, index) => index != lastIndex || !hasParams)
                .Count(p => !p.HasExplicitDefaultValue && p is { IsOptional: false, IsParams: false });

            // Generate runtime logic to handle variable argument counts
            writer.AppendLine("switch (args.Length)");
            writer.AppendLine("{");
            writer.Indent();

            // A trailing params/array parameter accepts any argument count >= the required minimum.
            // Emit explicit switch cases up to `maxExtraTrailingArgs` beyond the declared parameters;
            // the `default` arm binds larger counts dynamically (matching the reflection path).
            // Fixed-arity methods only need one case per optional parameter.
            // Both bounds in the loop guard are real: `casesToGenerate` caps total cases, while the
            // `+ maxExtraTrailingArgs` term caps how far past the declared arity we enumerate.
            const int maxParamsCases = 10;
            const int maxExtraTrailingArgs = 5;
            var casesToGenerate = hasParams ? maxParamsCases : parametersFromArgs.Length - requiredParamCount + 1;

            // Generate cases for each valid argument count
            for (var i = 0; i < casesToGenerate && requiredParamCount + i <= parametersFromArgs.Length + maxExtraTrailingArgs; i++)
            {
                var argCount = requiredParamCount + i;
                writer.AppendLine($"case {argCount.ToString(CultureInfo.InvariantCulture)}:");
                writer.Indent();
                writer.AppendLine("{");
                writer.Indent();

                // Build the arguments to pass, handling params arrays correctly
                var argsToPass = TupleArgumentHelper.GenerateArgumentAccessWithParams(parametersFromArgs, "args", argCount);

                // Add CancellationToken if present
                if (hasCancellationToken)
                {
                    const string cancellationTokenArgument = "context?.Execution.CancellationToken ?? global::System.Threading.CancellationToken.None";

                    // Omitted optionals normally get their defaults passed explicitly. When a default
                    // cannot be written out, the parameter is left out: a positional token would then
                    // bind to the first omitted slot, and a positional argument cannot follow the
                    // trailing array passed by name (CS8323), so the tokens need their names as well.
                    var nameTrailingTokens = argsToPass.Count < parametersFromArgs.Length;

                    // A token declared before a data parameter goes back to its declared position.
                    AddCancellationTokenArguments(argsToPass, parametersFromArgs, cancellationTokenArgument, nameTrailingTokens);
                }

                var typedMethodCall = $"instance.{methodName}({string.Join(", ", argsToPass)})";
                GenerateReturnHandling(writer, typedMethodCall, returnPattern);
                writer.Unindent();
                writer.AppendLine("}");
                writer.Unindent();
            }

            writer.AppendLine("default:");
            writer.Indent();
            if (requiredParamCount == parametersFromArgs.Length && !hasParams)
            {
                writer.AppendLine($"throw new global::System.ArgumentException($\"Expected exactly {parametersFromArgs.Length.ToString(CultureInfo.InvariantCulture)} argument{(parametersFromArgs.Length == 1 ? "" : "s")}, but got {{args.Length}}\");");
            }
            else if (hasParams)
            {
                // A trailing array/params parameter accepts any number of trailing values, so there
                // is no fixed upper bound — only a minimum (the required, non-collecting parameters).
                // Counts beyond the statically-generated cases are bound dynamically so behaviour
                // matches the reflection path (which has no such cap) — see issue #6120.
                if (requiredParamCount > 0)
                {
                    writer.AppendLine($"if (args.Length < {requiredParamCount.ToString(CultureInfo.InvariantCulture)})");
                    writer.AppendLine("{");
                    writer.Indent();
                    writer.AppendLine($"throw new global::System.ArgumentException($\"Expected at least {requiredParamCount.ToString(CultureInfo.InvariantCulture)} argument{(requiredParamCount == 1 ? "" : "s")}, but got {{args.Length}}\");");
                    writer.Unindent();
                    writer.AppendLine("}");
                }

                var dynamicArgs = TupleArgumentHelper.GenerateArgumentAccessWithParams(parametersFromArgs, "args", "args.Length");
                if (hasCancellationToken)
                {
                    const string cancellationTokenArgument = "context?.Execution.CancellationToken ?? global::System.Threading.CancellationToken.None";
                    AddCancellationTokenArguments(dynamicArgs, parametersFromArgs, cancellationTokenArgument, nameTrailingTokens: false);
                }

                var dynamicMethodCall = $"instance.{methodName}({string.Join(", ", dynamicArgs)})";
                GenerateReturnHandling(writer, dynamicMethodCall, returnPattern);
            }
            else
            {
                writer.AppendLine($"throw new global::System.ArgumentException($\"Expected between {requiredParamCount.ToString(CultureInfo.InvariantCulture)} and {parametersFromArgs.Length.ToString(CultureInfo.InvariantCulture)} arguments, but got {{args.Length}}\");");
            }
            writer.Unindent();

            writer.Unindent();
            writer.AppendLine("}");

            if (singleReferenceTupleParam is not null)
            {
                writer.Unindent();
                writer.AppendLine("}");
            }
        }

        if (wrapInTryCatch)
        {
            writer.Unindent();
            writer.AppendLine("}");
            WriteSynchronousExceptionHandler(writer);
        }
    }

    private static void WriteSynchronousExceptionHandler(CodeWriter writer)
    {
        writer.AppendLine("catch (global::System.Exception ex)");
        writer.AppendLine("{");
        writer.Indent();
        writer.AppendLine("return new global::System.Threading.Tasks.ValueTask(global::System.Threading.Tasks.Task.FromException(ex));");
        writer.Unindent();
        writer.AppendLine("}");
    }

    private static IEnumerable<AttributeData> GetTestAttributes(TestMethodMetadata testMethod)
    {
        return testMethod.MethodSymbol.GetAttributes()
            .Where(a => !DataSourceAttributeHelper.IsDataSourceAttribute(a.AttributeClass))
            .Concat(GetAttributesInheritedFromOverriddenMethods(testMethod.MethodSymbol))
            .Concat(testMethod.TypeSymbol.GetAttributesIncludingBaseTypes())
            .Concat(testMethod.TypeSymbol.ContainingAssembly.GetAttributes());
    }

    private static (int CancellationTokenCount, IParameterSymbol[] ParametersFromArgs) ParseInvokerParameters(IMethodSymbol methodSymbol)
    {
        // The engine passes the test's token to every CancellationToken parameter wherever it is
        // declared, so they take no row value (as in reflection mode).
        var parametersFromArgs = GetDataParameters(methodSymbol);
        return (methodSymbol.Parameters.Length - parametersFromArgs.Length, parametersFromArgs);
    }

    /// <summary>
    /// The parameters a data row binds to: every parameter except CancellationTokens, which the
    /// engine supplies wherever they are declared.
    /// </summary>
    /// <remarks>Keep in step with the other copies of this rule: TUnit0001 (<c>ParameterExtensions.WithoutTestMethodCancellationTokens</c>), the generator (<c>TestMetadataGenerator.GetDataParameters</c>), the runtime (<c>DataGeneratorMetadataCreator.FilterOutCancellationToken</c>, <c>DataUnwrapper</c>) and reflection discovery (<c>ReflectionTestMetadata</c>, <c>ReflectionTestDataCollector</c>).</remarks>
    private static IParameterSymbol[] GetDataParameters(IMethodSymbol methodSymbol)
        => methodSymbol.Parameters.Where(p => !p.Type.IsCancellationToken()).ToArray();

    private static HashSet<string> ExtractCategories(TestMethodMetadata testMethod)
    {
        var categories = new HashSet<string>();

        // Check method attributes
        foreach (var attr in GetMethodAttributesIncludingOverridden(testMethod))
        {
            if (attr.AttributeClass?.Name == "CategoryAttribute" &&
                attr.ConstructorArguments.Length > 0 &&
                attr.ConstructorArguments[0].Value is string category)
            {
                categories.Add(category);
            }
        }

        // Check class attributes
        foreach (var attr in testMethod.TypeSymbol.GetAttributes())
        {
            if (attr.AttributeClass?.Name == "CategoryAttribute" &&
                attr.ConstructorArguments.Length > 0 &&
                attr.ConstructorArguments[0].Value is string category)
            {
                categories.Add(category);
            }
        }

        // Check assembly attributes
        foreach (var attr in testMethod.TypeSymbol.ContainingAssembly.GetAttributes())
        {
            if (attr.AttributeClass?.Name == "CategoryAttribute" &&
                attr.ConstructorArguments.Length > 0 &&
                attr.ConstructorArguments[0].Value is string category)
            {
                categories.Add(category);
            }
        }

        return categories;
    }

    private static string[] ExtractProperties(TestMethodMetadata testMethod)
    {
        var properties = new List<string>();

        // Check method attributes
        foreach (var attr in GetMethodAttributesIncludingOverridden(testMethod))
        {
            if (attr.AttributeClass?.Name == "PropertyAttribute" &&
                attr.ConstructorArguments is [{ Value: string key } _, _, ..] &&
                attr.ConstructorArguments[1].Value is string value)
            {
                properties.Add($"{key}={value}");
            }
        }

        // Check class attributes
        foreach (var attr in testMethod.TypeSymbol.GetAttributes())
        {
            if (attr.AttributeClass?.Name == "PropertyAttribute" &&
                attr.ConstructorArguments.Length >= 2 &&
                attr.ConstructorArguments[0].Value is string key &&
                attr.ConstructorArguments[1].Value is string value)
            {
                properties.Add($"{key}={value}");
            }
        }

        // Check assembly attributes
        foreach (var attr in testMethod.TypeSymbol.ContainingAssembly.GetAttributes())
        {
            if (attr.AttributeClass?.Name == "PropertyAttribute" &&
                attr.ConstructorArguments.Length >= 2 &&
                attr.ConstructorArguments[0].Value is string key &&
                attr.ConstructorArguments[1].Value is string value)
            {
                properties.Add($"{key}={value}");
            }
        }

        return properties.Distinct().ToArray();
    }

    private static bool HasDataSources(TestMethodMetadata testMethod)
    {
        // Check for data source attributes on the method
        foreach (var attr in testMethod.MethodAttributes)
        {
            if (DataSourceAttributeHelper.IsDataSourceAttribute(attr.AttributeClass))
            {
                return true;
            }
        }

        // Constructor data sources can be inherited.
        foreach (var attr in testMethod.TypeSymbol.GetAttributesIncludingBaseTypes())
        {
            if (DataSourceAttributeHelper.IsDataSourceAttribute(attr.AttributeClass))
            {
                return true;
            }
        }

        return false;
    }

    private static int ExtractRepeatCount(TestMethodMetadata testMethod)
    {
        // Check method attributes first
        foreach (var attr in GetMethodAttributesIncludingOverridden(testMethod))
        {
            if (attr.AttributeClass?.Name == "RepeatAttribute" &&
                attr.AttributeClass.ContainingNamespace?.ToDisplayString() == "TUnit.Core" &&
                attr.ConstructorArguments.Length > 0 &&
                attr.ConstructorArguments[0].Value is int count)
            {
                return count;
            }
        }

        // Check class attributes
        foreach (var attr in testMethod.TypeSymbol.GetAttributes())
        {
            if (attr.AttributeClass?.Name == "RepeatAttribute" &&
                attr.AttributeClass.ContainingNamespace?.ToDisplayString() == "TUnit.Core" &&
                attr.ConstructorArguments.Length > 0 &&
                attr.ConstructorArguments[0].Value is int count)
            {
                return count;
            }
        }

        // Check assembly attributes
        foreach (var attr in testMethod.TypeSymbol.ContainingAssembly.GetAttributes())
        {
            if (attr.AttributeClass?.Name == "RepeatAttribute" &&
                attr.AttributeClass.ContainingNamespace?.ToDisplayString() == "TUnit.Core" &&
                attr.ConstructorArguments.Length > 0 &&
                attr.ConstructorArguments[0].Value is int count)
            {
                return count;
            }
        }

        return 0;
    }

    private static string[] ExtractDependsOn(TestMethodMetadata testMethod)
    {
        var dependencies = new List<string>();

        // Check method attributes
        foreach (var attr in GetMethodAttributesIncludingOverridden(testMethod))
        {
            var attrClass = attr.AttributeClass;
            if (attrClass == null)
            {
                continue;
            }

            // Handle DependsOnAttribute and DependsOnAttribute<T>
            if (attrClass.Name == "DependsOnAttribute" ||
                (attrClass.IsGenericType && attrClass.ConstructedFrom?.Name == "DependsOnAttribute"))
            {
                string? className = null;
                string? methodName = null;

                // For generic DependsOnAttribute<T>, get the type argument
                if (attrClass.IsGenericType && attrClass.TypeArguments.Length > 0)
                {
                    className = attrClass.TypeArguments[0].Name;
                }

                // Check constructor arguments for class type and method name
                for (int i = 0; i < attr.ConstructorArguments.Length; i++)
                {
                    var arg = attr.ConstructorArguments[i];
                    // Skip array arguments (like parameterTypes)
                    if (arg.Kind == TypedConstantKind.Array)
                    {
                        continue;
                    }
                    if (arg.Value is INamedTypeSymbol typeSymbol)
                    {
                        className = typeSymbol.Name;
                    }
                    else if (arg.Value is string strValue)
                    {
                        methodName = strValue;
                    }
                }

                // Format: "ClassName:MethodName", ":MethodName" for same-class, "ClassName:" for all in class
                var dependency = $"{className ?? ""}:{methodName ?? ""}";
                if (dependency != ":")
                {
                    dependencies.Add(dependency);
                }
            }
        }

        // Check class attributes (class-level DependsOn)
        foreach (var attr in testMethod.TypeSymbol.GetAttributes())
        {
            var attrClass = attr.AttributeClass;
            if (attrClass == null)
            {
                continue;
            }

            if (attrClass.Name == "DependsOnAttribute" ||
                (attrClass.IsGenericType && attrClass.ConstructedFrom?.Name == "DependsOnAttribute"))
            {
                string? className = null;
                string? methodName = null;

                if (attrClass.IsGenericType && attrClass.TypeArguments.Length > 0)
                {
                    className = attrClass.TypeArguments[0].Name;
                }

                for (int i = 0; i < attr.ConstructorArguments.Length; i++)
                {
                    var arg = attr.ConstructorArguments[i];
                    // Skip array arguments (like parameterTypes)
                    if (arg.Kind == TypedConstantKind.Array)
                    {
                        continue;
                    }
                    if (arg.Value is INamedTypeSymbol typeSymbol)
                    {
                        className = typeSymbol.Name;
                    }
                    else if (arg.Value is string strValue)
                    {
                        methodName = strValue;
                    }
                }

                var dependency = $"{className ?? ""}:{methodName ?? ""}";
                if (dependency != ":")
                {
                    dependencies.Add(dependency);
                }
            }
        }

        return dependencies.Distinct().ToArray();
    }

    private static string EscapeString(string value)
    {
        return value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\n", "\\n")
            .Replace("\r", "\\r")
            .Replace("\t", "\\t");
    }

    /// <summary>
    /// Emits a static field on the shared TUnit_TestRegistration partial class.
    /// All contributions merge into a single .cctor, reducing JIT overhead from O(N) methods to O(1).
    /// </summary>
    private static void EmitRegistrationField(CodeWriter writer, string fieldName, string registrarCall)
    {
        writer.AppendLine();
        writer.AppendLine("internal static partial class TUnit_TestRegistration");
        writer.AppendLine("{");
        writer.Indent();
        writer.AppendLine($"static readonly int _r_{fieldName} = {registrarCall};");
        writer.Unindent();
        writer.AppendLine("}");
    }

    /// <summary>
    /// Pre-generates the block for a test method's case in the class-level __Invoke switch.
    /// The <c>case N:</c> label is written when the per-class source is emitted, because the
    /// method index is only known once the class's methods are grouped.
    /// </summary>
    private static string PreGenerateInvokeBody(TestMethodMetadata testMethod)
    {
        var writer = new CodeWriter(includeHeader: false);

        var (cancellationTokenCount, parametersFromArgs) = ParseInvokerParameters(testMethod.MethodSymbol);
        var returnPattern = GetReturnPattern(testMethod.MethodSymbol);

        writer.AppendLine("{");
        writer.Indent();
        GenerateConcreteTestInvokerBody(writer, testMethod.MethodSymbol.Name, returnPattern, cancellationTokenCount, parametersFromArgs, wrapInTryCatch: false);
        writer.Unindent();
        writer.AppendLine("}");

        return writer.ToString();
    }

    /// <summary>
    /// Pre-generates the CreateAttributes static lambda body for a test method.
    /// Returns ALL attributes including data source attributes.
    /// Output: return [new TestAttribute(), new ArgumentsAttribute(1), ...];
    /// </summary>
    private static string PreGenerateCreateAttributesCode(TestMethodMetadata testMethod)
    {
        var writer = new CodeWriter(includeHeader: false);

        // Non-data-source attributes only — data sources are emitted separately on TestEntry
        writer.AppendLine("return");
        writer.AppendLine("[");
        writer.Indent();
        testMethod.CompilationContext.AttributeWriter.WriteAttributes(writer, GetTestAttributes(testMethod));
        writer.Unindent();
        writer.AppendLine("];");

        return writer.ToString();
    }

    private static StandardReturnType ClassifyReturnType(IMethodSymbol method)
    {
        if (method.ReturnsVoid)
        {
            return StandardReturnType.Void;
        }

        if (method.ReturnType is INamedTypeSymbol { Arity: 0, ContainingType: null } type
            && type.ContainingNamespace is
            {
                Name: "Tasks",
                ContainingNamespace.Name: "Threading",
                ContainingNamespace.ContainingNamespace.Name: "System",
                ContainingNamespace.ContainingNamespace.ContainingNamespace.IsGlobalNamespace: true
            })
        {
            return type.Name switch
            {
                "Task" => StandardReturnType.Task,
                "ValueTask" => StandardReturnType.ValueTask,
                _ => StandardReturnType.Custom
            };
        }

        return StandardReturnType.Custom;
    }

    private static TestMethodSourceCode PreGenerateMethodCode(TestMethodMetadata testMethod)
    {
        var writer = new CodeWriter(includeHeader: false);
        WriteFilterDataArguments(writer, testMethod, includeHasDataSource: false);
        var method = testMethod.MethodSymbol;
        var returnType = ClassifyReturnType(method);
        var methodName = testMethod.MethodSymbol.Name;
        var namespaceName = testMethod.TypeSymbol.GetMetadataNamespace();
        var simpleClassName = testMethod.TypeSymbol.GetNestedClassName();
        var fullyQualifiedName = string.IsNullOrEmpty(namespaceName)
            ? $"{simpleClassName}.{methodName}"
            : $"{namespaceName}.{simpleClassName}.{methodName}";

        return new TestMethodSourceCode
        {
            MethodName = methodName,
            FullyQualifiedName = fullyQualifiedName,
            FilePath = testMethod.FilePath,
            LineNumber = testMethod.LineNumber,
            StartColumnNumber = testMethod.StartColumnNumber,
            EndLineNumber = testMethod.EndLineNumber,
            EndColumnNumber = testMethod.EndColumnNumber,
            FilterDataArgumentsCode = writer.ToString(),
            ReturnType = returnType,
            CustomReturnTypeCode = returnType == StandardReturnType.Custom ? $"typeof({ReturnTypeForTypeOf(method.ReturnType)})" : null,
            ParametersCode = method.Parameters.Length == 0 ? null : MetadataGenerationHelper.GenerateParameterMetadataArrayForMethodExpression(method),
            InvokeBodyCode = PreGenerateInvokeBody(testMethod),
            TestDataSourcesCode = PreGenerateMethodDataSourcesExpression(testMethod),
            DependenciesCode = PreGenerateDependenciesExpression(method),
        };
    }

    /// <summary>
    /// The type to name in <c>typeof(...)</c> for a test method's return type. The metadata is emitted
    /// outside the method and its class, so a return type that uses a type parameter cannot name it.
    /// <see cref="TypeExtensions.GloballyQualified"/> opens a generic type whose arguments are type
    /// parameters (<c>Task&lt;T&gt;</c> becomes <c>Task&lt;&gt;</c>), but not one that nests them
    /// (<c>Task&lt;T[]&gt;</c>) or takes them from a containing type (<c>Outer&lt;T&gt;.Inner</c>), and a
    /// bare <c>T</c> or <c>T[]</c> has no open form. Those become the open generic type and
    /// <c>object</c>, as parameter metadata does.
    /// </summary>
    private static string ReturnTypeForTypeOf(ITypeSymbol returnType)
    {
        if (!ReferencesTypeParameter(returnType))
        {
            return returnType.GloballyQualified();
        }

        if (returnType is INamedTypeSymbol namedType)
        {
            return OpenGenericTypeOf(namedType);
        }

        return "object";

        // Include containing types when checking for open generic parameters:
        // Outer<T>.Inner has no type arguments of its own, but still mentions T.
        static bool ReferencesTypeParameter(ITypeSymbol type) => type switch
        {
            ITypeParameterSymbol => true,
            IArrayTypeSymbol arrayType => ReferencesTypeParameter(arrayType.ElementType),
            INamedTypeSymbol named => named.TypeArguments.Any(ReferencesTypeParameter)
                || (named.ContainingType is { } containingType && ReferencesTypeParameter(containingType)),
            _ => false,
        };

        // The unbound form of the type and every type that contains it, such as
        // global::Outer<>.Inner<,>. C# only accepts an unbound generic name in typeof when every
        // generic level is unbound. Roslyn displays Nullable<T> as `T?`, so the name is built from
        // the definition's parts rather than from its display string.
        static string OpenGenericTypeOf(INamedTypeSymbol type)
        {
            var definition = type.OriginalDefinition;
            var name = definition.Arity > 0
                ? $"{definition.Name}<{new string(',', definition.Arity - 1)}>"
                : definition.Name;

            if (definition.ContainingType is { } containingType)
            {
                return $"{OpenGenericTypeOf(containingType)}.{name}";
            }

            return definition.ContainingNamespace is { IsGlobalNamespace: false } containingNamespace
                ? $"{containingNamespace.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}.{name}"
                : $"global::{name}";
        }
    }

    /// <summary>
    /// Generates a MethodMetadataFactory.Create(...) call expression referencing __classType and __classMetadata.
    /// </summary>
    private static string GenerateMethodMetadataFactoryCall(IMethodSymbol methodSymbol)
    {
        var returnType = ReturnTypeForTypeOf(methodSymbol.ReturnType);
        var sb = new System.Text.StringBuilder();
        sb.Append($"global::TUnit.Core.MethodMetadataFactory.Create(\"{methodSymbol.Name}\", __classType, typeof({returnType}), __classMetadata");

        if (methodSymbol.TypeParameters.Length > 0)
        {
            sb.Append($", genericTypeCount: {methodSymbol.TypeParameters.Length.ToString(CultureInfo.InvariantCulture)}");
        }

        if (methodSymbol.Parameters.Length > 0)
        {
            var paramExpr = MetadataGenerationHelper.GenerateParameterMetadataArrayForMethodExpression(methodSymbol);
            if (paramExpr != null)
            {
                sb.Append($", parameters: {paramExpr}");
            }
        }

        sb.Append(')');
        return sb.ToString();
    }

    /// <summary>
    /// Returns a TestDependency[] expression, or null if empty (factory default).
    /// </summary>
    private static string? PreGenerateDependenciesExpression(IMethodSymbol methodSymbol)
    {
        var dependsOnAttributes = methodSymbol.GetAttributes()
            .Concat(methodSymbol.ContainingType.GetAttributes())
            .Where(attr => attr.AttributeClass?.Name == "DependsOnAttribute" &&
                          attr.AttributeClass.ContainingNamespace?.ToDisplayString() == "TUnit.Core")
            .ToArray();

        if (dependsOnAttributes.Length == 0)
        {
            return null;
        }

        var writer = new CodeWriter(includeHeader: false);
        writer.AppendLine("new global::TUnit.Core.TestDependency[]");
        writer.AppendLine("{");
        writer.Indent();
        for (var i = 0; i < dependsOnAttributes.Length; i++)
        {
            GenerateTestDependency(writer, dependsOnAttributes[i]);
            if (i < dependsOnAttributes.Length - 1)
            {
                writer.AppendLine(",");
            }
        }
        writer.Unindent();
        writer.AppendLine();
        writer.Append("}");
        return writer.ToString();
    }

    /// <summary>
    /// Returns an IDataSourceAttribute[] expression for method-level data sources, or null if empty.
    /// </summary>
    private static string? PreGenerateMethodDataSourcesExpression(TestMethodMetadata testMethod)
    {
        var methodDataSources = testMethod.MethodSymbol.GetAttributes()
            .Where(a => DataSourceAttributeHelper.IsDataSourceAttribute(a.AttributeClass))
            .ToArray();

        if (methodDataSources.Length == 0)
        {
            return null;
        }

        var writer = new CodeWriter(includeHeader: false);
        writer.AppendLine("new global::TUnit.Core.IDataSourceAttribute[]");
        writer.AppendLine("{");
        writer.Indent();
        foreach (var attr in methodDataSources)
        {
            GenerateDataSourceAttribute(writer, testMethod.CompilationContext, attr, testMethod.MethodSymbol, testMethod.TypeSymbol);
        }
        writer.Unindent();
        writer.Append("}");
        return writer.ToString();
    }

    /// <summary>
    /// Returns an IDataSourceAttribute[] expression for class-level data sources, or null if empty.
    /// </summary>
    private static string? PreGenerateClassDataSourcesExpression(INamedTypeSymbol typeSymbol, CompilationContext compilationContext)
    {
        var classDataSources = typeSymbol.GetAttributesIncludingBaseTypes()
            .Where(a => DataSourceAttributeHelper.IsDataSourceAttribute(a.AttributeClass))
            .ToArray();

        if (classDataSources.Length == 0)
        {
            return null;
        }

        var writer = new CodeWriter(includeHeader: false);
        writer.AppendLine("new global::TUnit.Core.IDataSourceAttribute[]");
        writer.AppendLine("{");
        writer.Indent();
        foreach (var attr in classDataSources)
        {
            GenerateDataSourceAttribute(writer, compilationContext, attr, GetClassSourceConstructor(typeSymbol, attr, typeSymbol, compilationContext), typeSymbol);
        }
        writer.Unindent();
        writer.Append("}");
        return writer.ToString();
    }


    /// <summary>
    /// Pre-generates init-only field accessors and trimming dependencies for the instance factory.
    /// Returns empty string if none needed.
    /// </summary>
    private static string PreGenerateReflectionFieldAccessors(INamedTypeSymbol typeSymbol, CompilationContext compilationContext)
    {
        var writer = new CodeWriter(includeHeader: false);
        GenerateReflectionFieldAccessors(writer, typeSymbol);
        PreserveInheritedPropertyProviders(writer, typeSymbol, compilationContext);
        var result = writer.ToString();
        return string.IsNullOrWhiteSpace(result) ? "" : result;
    }

    private static void RegisterInjectedProviders(IncrementalGeneratorInitializationContext context,
        IncrementalValueProvider<GenerationEnabled> enabled, Func<Compilation, GenerationState> getGenerationState)
    {
        // Data source fixtures need not have test methods. Attach their provider roots to
        // the property registration constructor that the module initializer already runs.
        var providers = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is PropertyDeclarationSyntax { AttributeLists.Count: > 0 }
                    or ParameterSyntax { AttributeLists.Count: > 0 }
                    or MethodDeclarationSyntax { AttributeLists.Count: > 0, ParameterList.Parameters.Count: > 0 }
                    or TypeDeclarationSyntax { AttributeLists.Count: > 0 },
                static (ctx, _) => ctx.Node)
            .Combine(enabled)
            .Where(static data => data.Right)
            .Combine(context.CompilationProvider)
            .SelectMany((data, token) =>
            {
                var ((node, _), compilation) = data;
                var state = getGenerationState(compilation);
                var model = state.GetSemanticModel(node.SyntaxTree);
                return GetInjectedProviders(model?.GetDeclaredSymbol(node, token), state.CompilationContext);
            })
            .Collect();

        context.RegisterSourceOutput(providers, static (output, items) =>
        {
            if (items.IsEmpty) return;
            var dependencies = string.Join("\n    ", items.Distinct(StringComparer.Ordinal));
            output.AddSource("InjectedProviderDependencies.g.cs", $$"""
                // <auto-generated/>
                namespace TUnit.Generated;
                internal static partial class TUnit_PropertyRegistration
                {
                    {{dependencies}}
                    static TUnit_PropertyRegistration() { }
                }
                """);
        });
    }

    private static ImmutableArray<string> GetInjectedProviders(ISymbol? target, CompilationContext compilationContext, AttributeData? inheritedSource = null)
        => GetInjectedTypes(target, compilationContext, inheritedSource).SelectMany(type => InheritedProviderDependencies(type, target, compilationContext)).ToImmutableArray();

    private static ImmutableArray<INamedTypeSymbol> GetInjectedTypes(ISymbol? target, CompilationContext compilationContext,
        AttributeData? inheritedSource = null, INamedTypeSymbol? receiver = null)
    {
        if (target == null) return ImmutableArray<INamedTypeSymbol>.Empty;
        ImmutableArray<INamedTypeSymbol>.Builder? types = null;
        var useTarget = false;
        foreach (var attribute in inheritedSource == null ? target.GetAttributes() : ImmutableArray.Create(inheritedSource))
        {
            // A source can supply a subtype or convert to the declared fixture.
            // Preserve providers on both sides of that conversion.
            if (!DataSourceAttributeHelper.IsBuiltIn(attribute.AttributeClass, "ClassDataSourceAttribute"))
            {
                if (!DataSourceAttributeHelper.IsDataSourceAttribute(attribute.AttributeClass)) continue;
                useTarget = true;
                if (DataSourceAttributeHelper.IsMethodSource(attribute.AttributeClass) && DataSourceAttributeHelper.CanReadMethodSourceArguments(attribute)
                    && (receiver ?? target as INamedTypeSymbol ?? target.ContainingType) is { } fixtureType
                    && GetMethodDataSourceProvider(fixtureType, attribute) is { } source)
                {
                    var resolved = TryAddMethodRow(source.Provider);
                    // Early registration can use the closed declaring type's provider
                    // before the derived fixture exists. Explicit providers stay fixed.
                    if (target is IPropertySymbol { ContainingType: { } declaration } && !SymbolEqualityComparer.Default.Equals(declaration, fixtureType)
                        && !CodeGenerationHelpers.ContainsTypeParameter(declaration) && GetMethodDataSourceProvider(declaration, attribute) is { } original
                        && !SymbolEqualityComparer.Default.Equals(original.Provider, source.Provider))
                        TryAddMethodRow(original.Provider);
                    if (resolved) continue;

                    bool TryAddMethodRow(ITypeSymbol provider)
                    {
                        if (ResolveMethodDataSourceMember(provider, source.Name, attribute, compilationContext.Compilation, runtimeProperty: target is IPropertySymbol) is not { } member) return false;
                        Add(GetMethodDataSourceRowType(member, compilationContext.MethodDataSourceRowTypes, compilationContext.Compilation,
                            normalizeReferenceArray: true, out _, out _, (target as IPropertySymbol)?.Type));
                        return true;
                    }
                }
                var row = DataSourceAttributeHelper.GetTypedDataSourceType(attribute.AttributeClass);
                // Discovery unwraps typed rows before injecting class and method arguments.
                if (row != null && target is IPropertySymbol destination)
                    Add(GetPropertySourceValue(row, destination.Type, compilationContext.MethodDataSourceRowTypes));
                else if (row != null && TypedDataSourceInference.GetInjectedRowTypes(row) is { } arguments)
                {
                    foreach (var argument in arguments) Add(argument);
                }
                else Add(row);
                continue;
            }
            // ClassDataSource<T> also produces a typed row. The non-generic
            // attribute below returns its resolved instances directly.
            foreach (var argument in attribute.AttributeClass!.TypeArguments)
                Add(target is IPropertySymbol property ? GetPropertySourceValue(argument, property.Type, compilationContext.MethodDataSourceRowTypes) : argument);
            foreach (var argument in attribute.ConstructorArguments)
            {
                if (argument.Kind == TypedConstantKind.Array && !argument.IsNull)
                {
                    foreach (var item in argument.Values) Add(item.Value as ITypeSymbol);
                }
                else if (argument.Kind == TypedConstantKind.Type) Add(argument.Value as ITypeSymbol);
            }
            useTarget = true;
        }
        if (useTarget)
        {
            if (target is IPropertySymbol property) Add(property.Type);
            if (target is IParameterSymbol parameter) Add(parameter.Type);
            if (target is IMethodSymbol method)
                foreach (var argument in method.Parameters) Add(argument.Type);
            if (target is INamedTypeSymbol fixture)
                foreach (var constructor in fixture.InstanceConstructors)
                    foreach (var argument in constructor.Parameters) Add(argument.Type);
        }
        return types?.ToImmutable() ?? ImmutableArray<INamedTypeSymbol>.Empty;

        void Add(ITypeSymbol? symbol)
        {
            if (symbol is INamedTypeSymbol type && (type.IsGenericType || type.BaseType?.SpecialType == SpecialType.None) &&
                (types == null || !types.Contains(type, SymbolEqualityComparer.Default)))
                (types ??= ImmutableArray.CreateBuilder<INamedTypeSymbol>()).Add(type);
        }
    }

    private static ITypeSymbol GetPropertySourceValue(ITypeSymbol row, ITypeSymbol propertyType, MethodDataSourceRowTypes types, bool methodSource = false)
    {
        // ToObjectArray invokes one Func before splitting a tuple. Method sources
        // keep a tuple whole when the destination itself expects a tuple.
        row = InvokeFunc(row);
        propertyType = propertyType.GetNullableUnderlyingType() ?? propertyType;
        var elements = GetTupleElementTypes(row.GetNullableUnderlyingType() ?? row, remainingTupleBases: 50);
        if (methodSource && GetTupleElementTypes(propertyType, remainingTupleBases: 50) != null)
        {
            if (elements != null) return row;
            row = InvokeFunc(row); // A non-tuple continues through ToObjectArrayWithTypes.
        }
        else if (elements is { Length: > 0 } && (!propertyType.IsTupleType || elements.Length == 1))
            row = elements[0];

        // After TupleValueResolver selects a value, PropertyValueProcessor invokes
        // a parameterless delegate once, including a custom delegate.
        return row is INamedTypeSymbol { DelegateInvokeMethod: { Parameters.Length: 0 } invoke } ? invoke.ReturnType : row;

        ITypeSymbol InvokeFunc(ITypeSymbol type)
            => type is INamedTypeSymbol { TypeArguments: [var result] } named && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, types.FuncType)
                ? result : type;
    }

    private static void PreserveInheritedPropertyProviders(CodeWriter writer, INamedTypeSymbol fixture, CompilationContext compilationContext)
    {
        var dependencies = InheritedProviderDependencies(fixture, injectionTarget: null, compilationContext);
        // The syntax pass sees the source on the base declaration, but its rows
        // bind to the concrete test class's constructor.
        if (fixture.BaseType is { SpecialType: SpecialType.None } parent)
        {
            foreach (var source in parent.GetAttributesIncludingBaseTypes())
            {
                if (!DataSourceAttributeHelper.IsDataSourceAttribute(source.AttributeClass)) continue;
                var constructor = GetClassSourceConstructor(fixture, source, fixture.OriginalDefinition, compilationContext);
                if (constructor != null) dependencies = dependencies.Concat(GetInjectedProviders(constructor, compilationContext, source));
            }
        }
        foreach (var dependency in dependencies.Distinct(StringComparer.Ordinal))
            writer.AppendLine(dependency);
    }

    private static void PreserveMethodArgumentProviders(CodeWriter writer, INamedTypeSymbol invocationType, IMethodSymbol method,
        List<ConcreteInstantiation> entries, CompilationContext compilationContext)
    {
        if (!method.IsGenericMethod) return;
        var declaration = invocationType.GetMembers(method.Name).OfType<IMethodSymbol>()
            .FirstOrDefault(candidate => SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, method.OriginalDefinition));
        if (declaration == null) return;

        // A single invoker can serve several closed method entries. Only the parameters
        // changed by method substitution were unavailable to the class and syntax passes.
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.MethodTypeArgs.Length != declaration.Arity || entry.MethodConstraintViolations != null || entry.HasNoClassRow) continue;
            var closed = declaration.Construct(entry.MethodTypeArgs);
            var targets = GetInjectedTypes(closed, compilationContext);
            foreach (var parameter in closed.Parameters)
            {
                if (parameter.Type is not INamedTypeSymbol type || SymbolEqualityComparer.Default.Equals(type, declaration.Parameters[parameter.Ordinal].Type)) continue;
                if (!targets.Contains(type, SymbolEqualityComparer.Default) && !GetInjectedTypes(parameter, compilationContext).Contains(type, SymbolEqualityComparer.Default)) continue;
                foreach (var dependency in InheritedProviderDependencies(type, parameter, compilationContext))
                    if (written.Add(dependency)) writer.AppendLine(dependency);
            }
        }
    }

    private static IEnumerable<ISymbol> ClosedInjectionTargets(INamedTypeSymbol fixture, bool testFixture)
    {
        var inheritedTests = testFixture && fixture.GetAttributes().Any(a => DataSourceAttributeHelper.IsBuiltIn(a.AttributeClass, "InheritsTestsAttribute"))
            ? CollectInheritedTestMethods(fixture) : null;
        for (var type = fixture; type is { SpecialType: SpecialType.None }; type = type.BaseType)
        {
            var closedGeneric = type.IsGenericType && !type.IsUnboundGenericType && !CodeGenerationHelpers.ContainsTypeParameter(type);
            var declaredHere = SymbolEqualityComparer.Default.Equals(type, fixture);
            if (!closedGeneric && declaredHere) continue;
            foreach (var member in type.GetMembers())
            {
                // The target type can stay unchanged while a closed or derived
                // receiver supplies a more specific row from its source member.
                if (member is IPropertySymbol { IsIndexer: false, SetMethod: not null } property &&
                    (closedGeneric && CodeGenerationHelpers.ContainsTypeParameter(property.OriginalDefinition.Type) || HasMethodSource(property)))
                    yield return property;
                if (member is not IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.Constructor, Parameters.Length: > 0 } method) continue;
                var substituted = closedGeneric && method.OriginalDefinition.Parameters.Any(p => CodeGenerationHelpers.ContainsTypeParameter(p.Type));
                if (!substituted && !(declaredHere
                    ? testFixture && (method.MethodKind == MethodKind.Constructor || method.GetAttributes().Any(a => a.IsTestAttribute()))
                    : inheritedTests?.Contains(method, SymbolEqualityComparer.Default) == true)) continue;
                ISymbol target = method.MethodKind == MethodKind.Constructor ? type : method;
                if (substituted || HasMethodSource(target)) yield return target;
                foreach (var parameter in method.Parameters)
                    if (substituted || HasMethodSource(parameter)) yield return parameter;
            }
        }

        static bool HasMethodSource(ISymbol target)
            => target.GetAttributes().Any(a => DataSourceAttributeHelper.IsMethodSource(a.AttributeClass));
    }

    private sealed class ProviderVisit(INamedTypeSymbol type, int depth)
    {
        public INamedTypeSymbol Type { get; } = type;
        public int Depth { get; } = depth;
        public HashSet<ProviderVisit>? Blockers;
    }

    private static IEnumerable<string> InheritedProviderDependencies(INamedTypeSymbol fixture, ISymbol? injectionTarget, CompilationContext compilationContext)
    {
        if (!fixture.IsGenericType && fixture.BaseType?.SpecialType != SpecialType.None) yield break;

        const int maxTupleDepth = 50;
        var visits = new Dictionary<INamedTypeSymbol, List<ProviderVisit>>(SymbolEqualityComparer.Default);
        Dictionary<ITypeSymbol, int>? nestingDepths = null;
        var pending = new Stack<(INamedTypeSymbol Type, ImmutableStack<ProviderVisit> Path, int Depth)>();
        pending.Push((fixture, ImmutableStack<ProviderVisit>.Empty, injectionTarget is null or IPropertySymbol ? maxTupleDepth : 0));
        while (pending.Count > 0)
        {
            var (current, path, depth) = pending.Pop();

            // Holder<Holder<T>> can shrink to Holder<T>. Stop the reverse expansion
            // only on this path, so a separate branch can still visit the closed type.
            var ancestor = path.FirstOrDefault(v => SymbolEqualityComparer.Default.Equals(v.Type.OriginalDefinition, current.OriginalDefinition));
            if (ancestor != null && Nesting(current) > Nesting(ancestor.Type))
            {
                RecordBlocker(path, ancestor);
                continue;
            }
            var testFixture = injectionTarget == null && SymbolEqualityComparer.Default.Equals(current, fixture);
            if (!visits.TryGetValue(current, out var previous))
            {
                visits.Add(current, previous = []);
                foreach (var dependency in ProviderDependencies(current, testFixture))
                    yield return dependency;
            }
            // Converging paths can share a completed expansion unless an ancestor
            // cut off a branch. A back-edge to a still active visit is itself a cut.
            else if (previous.FirstOrDefault(v => v.Depth <= depth && (v.Blockers == null || v.Blockers.All(path.Contains))) is { } reused)
            {
                if (path.Contains(reused)) RecordBlocker(path, reused);
                else if (reused.Blockers != null)
                    foreach (var blocker in reused.Blockers) RecordBlocker(path, blocker);
                continue;
            }
            var visit = new ProviderVisit(current, depth);
            previous.Add(visit);

            var next = path.Push(visit);
            foreach (var target in ClosedInjectionTargets(current, testFixture))
                foreach (var child in GetInjectedTypes(target, compilationContext, receiver: current))
                    pending.Push((child, next, target is IPropertySymbol ? maxTupleDepth : 0));

            // TupleArguments.Expand also injects the elements of class and method arguments.
            // A tuple subclass can grow its own generic arguments at every hop.
            if (depth >= maxTupleDepth) continue;
            var tuple = current.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ? current.TypeArguments[0] : current;
            if (GetTupleElementTypes(tuple, remainingTupleBases: 50) is not { } elements) continue;
            foreach (var element in elements)
                if (element is INamedTypeSymbol named) pending.Push((named, next, depth + 1));
        }

        // Only descendants of this exact visit depend on its restriction. The
        // blocker and its own parents can still reuse the whole subtree.
        static void RecordBlocker(ImmutableStack<ProviderVisit> path, ProviderVisit blocker)
        {
            foreach (var visit in path)
            {
                if (ReferenceEquals(visit, blocker)) break;
                (visit.Blockers ??= []).Add(blocker);
            }
        }

        int Nesting(ITypeSymbol symbol)
        {
            nestingDepths ??= new(SymbolEqualityComparer.Default);
            if (nestingDepths.TryGetValue(symbol, out var cached)) return cached;
            if (symbol is IArrayTypeSymbol array) return nestingDepths[symbol] = 1 + Nesting(array.ElementType);
            if (symbol is not INamedTypeSymbol { IsGenericType: true } named) return 0;
            var depth = named.ContainingType is { } outer ? Nesting(outer) : 0;
            foreach (var argument in named.TypeArguments) depth = Math.Max(depth, Nesting(argument));
            return nestingDepths[symbol] = 1 + depth;
        }
    }

    private static IEnumerable<string> ProviderDependencies(INamedTypeSymbol fixture, bool testFixture)
    {
        // Injection metadata names the declaring property, but a name-only source can bind to a
        // provider on the concrete fixture. TestEntry preserves public members only on the test class.
        for (var owner = fixture.BaseType; owner is { SpecialType: SpecialType.None }; owner = owner.BaseType)
        {
            foreach (var member in owner.GetMembers())
            {
                if (member is not IPropertySymbol { IsIndexer: false, SetMethod: not null } property)
                    continue;

                foreach (var attribute in property.GetAttributes())
                {
                    if (attribute.AttributeClass is not { } source || !DataSourceAttributeHelper.IsMethodSource(source))
                        continue;

                    string? name = null;
                    if (DataSourceAttributeHelper.CanReadMethodSourceArguments(attribute))
                    {
                        if (source.IsGenericType || attribute.ConstructorArguments is not [{ Kind: TypedConstantKind.Primitive, Value: string provider }])
                            continue;
                        name = provider;
                    }
                    else if (source.GetBaseTypes().Any(t => t.IsGenericType && DataSourceAttributeHelper.IsBuiltIn(t, "MethodDataSourceAttribute")))
                        continue; // MethodDataSource<T> always specifies a provider type.

                    for (var type = fixture; type != null && !SymbolEqualityComparer.Default.Equals(type, owner); type = type.BaseType)
                    {
                        // A runtime wrapper can choose the name in its constructor. Keep only possible
                        // providers between the concrete fixture and the property's declaration.
                        var candidates = name != null ? type.GetMembers(name) : type.GetMembers().Where(m => !m.IsImplicitlyDeclared &&
                            m is IFieldSymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary, ReturnsVoid: false } or IPropertySymbol { IsIndexer: false, GetMethod: not null });
                        foreach (var candidate in candidates)
                        {
                            if (!(candidate is IFieldSymbol || candidate is IMethodSymbol or IPropertySymbol &&
                                (!testFixture || candidate.DeclaredAccessibility != Accessibility.Public)))
                                continue;

                            // An intermediate base can require an extern alias. DynamicDependency accepts
                            // its documentation ID without the T: prefix, including nested generic types.
                            var target = (!testFixture || !SymbolEqualityComparer.Default.Equals(type, fixture)) && type.OriginalDefinition.GetDocumentationCommentId() is { } typeId
                                ? $"{SymbolDisplay.FormatLiteral(typeId.Substring(2), quote: true)}, {SymbolDisplay.FormatLiteral(type.ContainingAssembly.Name, quote: true)}"
                                : $"typeof({type.GloballyQualified()})";
                            yield return $"[global::System.Diagnostics.CodeAnalysis.DynamicDependency({SymbolDisplay.FormatLiteral(candidate.Name, quote: true)}, {target})]";
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Pre-generates everything the per-class TestSource needs from one test method, while its symbols
    /// are available. Index-dependent parts (method index, attribute group) are assigned when grouping.
    /// </summary>
    private static PerClassTestMethodCode PreGeneratePerClassMethodCode(TestMethodMetadata testMethod, ClassLevelCode classCode)
    {
        return new PerClassTestMethodCode
        {
            ClassFullyQualified = classCode.ClassFullyQualified,
            TestSourceName = classCode.TestSourceName,
            InstanceFactoryBodyCode = classCode.InstanceFactoryBodyCode,
            ReflectionFieldAccessorsCode = classCode.ReflectionFieldAccessorsCode,
            ClassMetadataExpression = classCode.ClassMetadataExpression,
            AttributesCode = PreGenerateCreateAttributesCode(testMethod),
            ClassDataSourcesCode = classCode.ClassDataSourcesCode,
            Method = PreGenerateMethodCode(testMethod),
        };
    }

    private static IEnumerable<ClassTestGroup> GroupMethodsByClass(ImmutableArray<PerClassTestMethodCode?> methods)
    {
        // A type's fully qualified name identifies it within a compilation, so grouping by it matches
        // grouping by symbol while keeping the pipeline free of symbols.
        return methods
            .Where(m => m is not null)
            .Select(m => m!)
            .GroupBy(m => m.ClassFullyQualified, StringComparer.Ordinal)
            .Select(g =>
            {
                var methodsList = g.ToList();
                var first = methodsList[0];

                var classFilePath = first.Method.FilePath;
                var hasMultipleFiles = false;

                // Deduplicate attribute factory bodies
                var bodyToIndex = new Dictionary<string, int>();
                var distinctBodies = new List<string>();
                var methodSourceCodes = new List<TestMethodSourceCode>(methodsList.Count);
                for (var i = 0; i < methodsList.Count; i++)
                {
                    var m = methodsList[i];
                    hasMultipleFiles |= m.Method.FilePath != classFilePath;

                    if (!bodyToIndex.TryGetValue(m.AttributesCode, out var attributeGroupIndex))
                    {
                        attributeGroupIndex = distinctBodies.Count;
                        bodyToIndex[m.AttributesCode] = attributeGroupIndex;
                        distinctBodies.Add(m.AttributesCode);
                    }

                    methodSourceCodes.Add(m.Method with
                    {
                        MethodIndex = i,
                        AttributeGroupIndex = attributeGroupIndex,
                    });
                }

                return new ClassTestGroup
                {
                    ClassFullyQualified = first.ClassFullyQualified,
                    TestSourceName = first.TestSourceName,
                    Methods = methodSourceCodes.ToEquatableArray(),
                    AttributeGroups = distinctBodies.ToEquatableArray(),
                    InstanceFactoryBodyCode = first.InstanceFactoryBodyCode,
                    ReflectionFieldAccessorsCode = first.ReflectionFieldAccessorsCode,
                    ClassMetadataExpression = first.ClassMetadataExpression,
                    ClassDataSourcesCode = first.ClassDataSourcesCode,
                    ClassFilePath = hasMultipleFiles
                        ? methodSourceCodes.GroupBy(m => m.FilePath, StringComparer.Ordinal).OrderByDescending(group => group.Count()).First().Key
                        : classFilePath,
                };
            });
    }

    private static void GeneratePerClassTestSource(SourceProductionContext context, ClassTestGroup classGroup)
    {
        try
        {
            var writer = new CodeWriter();
            GenerateFileHeader(writer);

            writer.AppendLine("[global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverageAttribute]");
            writer.AppendLine($"[global::System.CodeDom.Compiler.GeneratedCode(\"TUnit\", \"{typeof(TestMetadataGenerator).Assembly.GetName().Version}\")]");
            writer.AppendLine($"internal static class {classGroup.TestSourceName}");
            writer.AppendLine("{");
            writer.Indent();

            // Reflection field accessors (for init-only properties with data sources)
            if (!string.IsNullOrEmpty(classGroup.ReflectionFieldAccessorsCode))
            {
                writer.AppendRaw(classGroup.ReflectionFieldAccessorsCode);
            }

            // CreateInstance — shared across all entries (1 per class)
            writer.AppendLine($"private static {classGroup.ClassFullyQualified} __CreateInstance(global::System.Type[] typeArgs, object?[] args)");
            writer.AppendLine("{");
            writer.Indent();
            writer.AppendRaw(classGroup.InstanceFactoryBodyCode);
            writer.Unindent();
            writer.AppendLine("}");

            // Consolidated __Invoke switch — 1 method for ALL tests in this class
            writer.AppendLine($"private static global::System.Threading.Tasks.ValueTask __Invoke({classGroup.ClassFullyQualified} instance, int methodIndex, object?[] args, global::System.Threading.CancellationToken cancellationToken)");
            writer.AppendLine("{");
            writer.Indent();
            // One exception handler around the whole switch: a handler per case multiplies the
            // method's IL and exception clauses by the number of tests in the class.
            writer.AppendLine("try");
            writer.AppendLine("{");
            writer.Indent();
            writer.AppendLine("switch (methodIndex)");
            writer.AppendLine("{");
            writer.Indent();
            foreach (var method in classGroup.Methods)
            {
                writer.AppendLine($"case {method.MethodIndex.ToString(CultureInfo.InvariantCulture)}:");
                writer.AppendRaw(method.InvokeBodyCode);
            }
            writer.AppendLine("default:");
            writer.Indent();
            writer.AppendLine("throw new global::System.ArgumentOutOfRangeException(nameof(methodIndex));");
            writer.Unindent();
            writer.Unindent();
            writer.AppendLine("}");
            writer.Unindent();
            writer.AppendLine("}");
            WriteSynchronousExceptionHandler(writer);
            writer.Unindent();
            writer.AppendLine("}");

            // Consolidated __Attributes switch — 1 method for ALL attribute groups in this class
            // Always emitted (even if no groups) since TestEntry references it unconditionally
            writer.AppendLine("private static global::System.Attribute[] __Attributes(int groupIndex)");
            writer.AppendLine("{");
            writer.Indent();
            if (classGroup.AttributeGroups.Length > 0)
            {
                writer.AppendLine("switch (groupIndex)");
                writer.AppendLine("{");
                writer.Indent();
                for (int i = 0; i < classGroup.AttributeGroups.Length; i++)
                {
                    writer.AppendLine($"case {i.ToString(CultureInfo.InvariantCulture)}:");
                    writer.AppendLine("{");
                    writer.Indent();
                    writer.AppendRaw(classGroup.AttributeGroups[i]);
                    writer.Unindent();
                    writer.AppendLine("}");
                }
                writer.AppendLine("default:");
                writer.Indent();
                writer.AppendLine("throw new global::System.ArgumentOutOfRangeException(nameof(groupIndex));");
                writer.Unindent();
                writer.Unindent();
                writer.AppendLine("}");
            }
            else
            {
                writer.AppendLine("throw new global::System.ArgumentOutOfRangeException(nameof(groupIndex));");
            }
            writer.Unindent();
            writer.AppendLine("}");

            var entryType = $"global::TUnit.Core.TestEntry<{classGroup.ClassFullyQualified}>";
            writer.AppendLine($"public static readonly {entryType}[] Entries;");
            writer.AppendLine($"static {classGroup.TestSourceName}()");
            writer.AppendLine("{");
            writer.Indent();
            writer.AppendLine($"var __builder = new global::TUnit.Core.TestEntryBuilder<{classGroup.ClassFullyQualified}>(");
            writer.Indent();
            writer.AppendRaw($"classMetadata: {classGroup.ClassMetadataExpression},");
            writer.AppendLine("createInstance: __CreateInstance,");
            writer.AppendLine("invokeBody: __Invoke,");
            writer.AppendLine("createAttributes: __Attributes,");
            if (classGroup.ClassDataSourcesCode != null)
            {
                writer.AppendRaw($"createClassDataSources: static () => {classGroup.ClassDataSourcesCode},");
            }
            writer.AppendLine($"filePath: {SymbolDisplay.FormatLiteral(classGroup.ClassFilePath, quote: true)});");
            writer.Unindent();
            if (ShouldChunkEntries(classGroup))
            {
                WriteChunkedEntries(writer, classGroup, entryType);
            }
            else
            {
                writer.AppendLine($"Entries = new {entryType}[]");
                writer.AppendLine("{");
                writer.Indent();
                foreach (var method in classGroup.Methods)
                {
                    WriteTestEntryFactoryCall(writer, classGroup, method, ",");
                }
                writer.Unindent();
                writer.AppendLine("};");
                writer.Unindent();
                writer.AppendLine("}");
            }

            writer.Unindent();
            writer.AppendLine("}");

            EmitRegistrationField(writer, classGroup.TestSourceName,
                $"global::TUnit.Core.SourceRegistrar.RegisterEntries<{classGroup.ClassFullyQualified}>(static () => {classGroup.TestSourceName}.Entries)");

            context.AddSource($"{classGroup.TestSourceName}.g.cs", SourceText.From(writer.ToString(), Encoding.UTF8));
        }
        catch (Exception ex)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                new DiagnosticDescriptor(
                    GeneratorDiagnosticIds.PerClassTestSourceGenerationFailed,
                    "Per-Class TestSource Generation Error",
                    "Failed to generate per-class TestSource for {0}: {1}",
                    "TUnit",
                    DiagnosticSeverity.Error,
                    true),
                Location.None,
                classGroup.ClassFullyQualified,
                ex.ToString()));
        }
    }

    // Nested-construction entries per __FillEntriesN method. Measured on a 10,000 test
    // data-driven suite: 10 minimised total JIT time (5 and 25 were both slower).
    private const int NestedEntriesPerFillMethod = 10;

    // Total entries per __FillEntriesN method, bounding runs of plain entries in a chunked class.
    // Plain entries JIT at roughly linear cost (~6ms per 100-entry plain class), while each extra
    // fill method costs roughly 0.15ms (from the 1-entry-per-method measurement), so 100 keeps
    // plain runs at the measured plain-class shape for about 2.5% extra method overhead.
    private const int EntriesPerFillMethod = 100;

    /// <summary>
    /// True when an entry builds nested objects (data source attributes, parameter metadata,
    /// dependencies, return types) while the outer factory call's arguments are still on the
    /// evaluation stack. The JIT spills those pending arguments into fresh temporaries at every
    /// nested call, so the temporaries grow with the number of such entries in the method and its
    /// JIT time grows faster than linearly (~60ms per 100-entry class for [Arguments] tests).
    /// Plain entries pass only constants and cached fields, so they add no spill temporaries.
    /// </summary>
    private static bool HasNestedConstruction(TestMethodSourceCode method)
    {
        return method.TestDataSourcesCode != null
            || method.DependenciesCode != null
            || method.ParametersCode != null
            || method.CustomReturnTypeCode != null;
    }

    /// <summary>
    /// True when the class has more nested-construction entries than one fill method holds.
    /// Plain entries never trigger chunking, so a large class of plain tests with a few
    /// data-driven ones keeps its single array initializer.
    /// </summary>
    private static bool ShouldChunkEntries(ClassTestGroup classGroup)
    {
        var nested = 0;
        foreach (var method in classGroup.Methods)
        {
            if (HasNestedConstruction(method) && ++nested > NestedEntriesPerFillMethod)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Builds the Entries array in fill methods instead of one static constructor array initializer.
    /// Each fill method holds at most <see cref="NestedEntriesPerFillMethod"/> nested-construction
    /// entries and at most <see cref="EntriesPerFillMethod"/> entries in total. Plain entries are
    /// cheap, so runs of them share a fill method with nested entries up to the larger total cap.
    /// A new fill method starts when the next entry would exceed either limit.
    /// </summary>
    private static void WriteChunkedEntries(CodeWriter writer, ClassTestGroup classGroup, string entryType)
    {
        var methods = classGroup.Methods.AsArray();

        // Start index of each fill method, in entry order.
        var chunkStarts = new List<int> { 0 };
        var nestedInChunk = 0;
        var entriesInChunk = 0;
        for (var i = 0; i < methods.Length; i++)
        {
            var nested = HasNestedConstruction(methods[i]);
            if (entriesInChunk == EntriesPerFillMethod
                || (nested && nestedInChunk == NestedEntriesPerFillMethod))
            {
                chunkStarts.Add(i);
                nestedInChunk = 0;
                entriesInChunk = 0;
            }

            entriesInChunk++;
            if (nested)
            {
                nestedInChunk++;
            }
        }

        writer.AppendLine($"var entries = new {entryType}[{methods.Length.ToString(CultureInfo.InvariantCulture)}];");
        for (var chunk = 0; chunk < chunkStarts.Count; chunk++)
        {
            writer.AppendLine($"__FillEntries{chunk.ToString(CultureInfo.InvariantCulture)}(in __builder, entries);");
        }
        writer.AppendLine("Entries = entries;");
        writer.Unindent();
        writer.AppendLine("}");

        for (var chunk = 0; chunk < chunkStarts.Count; chunk++)
        {
            writer.AppendLine($"private static void __FillEntries{chunk.ToString(CultureInfo.InvariantCulture)}(in global::TUnit.Core.TestEntryBuilder<{classGroup.ClassFullyQualified}> __builder, {entryType}[] entries)");
            writer.AppendLine("{");
            writer.Indent();
            var end = chunk + 1 < chunkStarts.Count ? chunkStarts[chunk + 1] : methods.Length;
            for (var i = chunkStarts[chunk]; i < end; i++)
            {
                writer.Append($"entries[{i.ToString(CultureInfo.InvariantCulture)}] = ");
                WriteTestEntryFactoryCall(writer, classGroup, methods[i], ";");
            }
            writer.Unindent();
            writer.AppendLine("}");
        }
    }

    private static bool IsPlainEntry(TestMethodSourceCode method, string classFilePath) =>
        !HasNestedConstruction(method) && method.FilterDataArgumentsCode.Length == 0 && method.FilePath == classFilePath;

    private static void WriteTestEntryFactoryCall(CodeWriter writer, ClassTestGroup classGroup, TestMethodSourceCode method, string terminator)
    {
        var plain = IsPlainEntry(method, classGroup.ClassFilePath);
        var factory = plain ? method.ReturnType switch
        {
            StandardReturnType.Void => "CreateVoid",
            StandardReturnType.Task => "CreateTask",
            StandardReturnType.ValueTask => "CreateValueTask",
            _ => throw new InvalidOperationException()
        } : "Create";
        writer.AppendLine($"__builder.{factory}(");
        writer.Indent();
        writer.AppendLine($"methodName: \"{EscapeString(method.MethodName)}\",");
        writer.AppendLine($"fullyQualifiedName: \"{EscapeString(method.FullyQualifiedName)}\",");
        WriteSourceLocationArguments(writer, method.FilePath == classGroup.ClassFilePath ? null : method.FilePath,
            method.LineNumber, method.StartColumnNumber, method.EndLineNumber, method.EndColumnNumber);
        writer.AppendRaw(method.FilterDataArgumentsCode);
        if (method.TestDataSourcesCode != null)
        {
            writer.AppendLine($"testDataSources: {method.TestDataSourcesCode},");
        }
        if (method.DependenciesCode != null)
        {
            writer.AppendLine($"dependencies: {method.DependenciesCode},");
        }
        if (!plain && method.ReturnType != StandardReturnType.Task)
        {
            var returnType = method.CustomReturnTypeCode ?? (method.ReturnType == StandardReturnType.Void
                ? "global::TUnit.Core.TestEntryFactory.VoidReturnType"
                : "global::TUnit.Core.TestEntryFactory.ValueTaskReturnType");
            writer.AppendLine($"returnType: {returnType},");
        }
        if (method.ParametersCode != null)
        {
            writer.AppendRaw($"parameters: {method.ParametersCode},");
        }
        writer.AppendLine($"methodIndex: {method.MethodIndex.ToString(CultureInfo.InvariantCulture)},");
        writer.AppendLine($"attributeGroupIndex: {method.AttributeGroupIndex.ToString(CultureInfo.InvariantCulture)}){terminator}");
        writer.Unindent();
    }

    private enum TestReturnPattern
    {
        Void,        // void methods
        ValueTask,   // ValueTask
        ValueTaskOfT, // ValueTask<T>
        Task,        // Task or Task<T>
        Unknown      // F# Async, custom awaitables, etc.
    }

    private static TestReturnPattern GetReturnPattern(IMethodSymbol method)
    {
        if (method.ReturnType.SpecialType == SpecialType.System_Void)
        {
            return TestReturnPattern.Void;
        }

        var returnTypeName = method.ReturnType.ToDisplayString();

        if (returnTypeName == "System.Threading.Tasks.ValueTask")
        {
            return TestReturnPattern.ValueTask;
        }

        if (returnTypeName.StartsWith("System.Threading.Tasks.ValueTask<", StringComparison.Ordinal))
        {
            return TestReturnPattern.ValueTaskOfT;
        }

        if (returnTypeName.StartsWith("System.Threading.Tasks.Task", StringComparison.Ordinal) ||
            returnTypeName.StartsWith("Task<", StringComparison.Ordinal))
        {
            return TestReturnPattern.Task;
        }

        return TestReturnPattern.Unknown;
    }

    private static void GenerateReturnHandling(
        CodeWriter writer,
        string methodCall,
        TestReturnPattern returnPattern)
    {
        switch (returnPattern)
        {
            case TestReturnPattern.Void:
                writer.AppendLine($"{methodCall};");
                writer.AppendLine("return default(global::System.Threading.Tasks.ValueTask);");
                break;

            case TestReturnPattern.ValueTask:
                writer.AppendLine($"return {methodCall};");
                break;

            case TestReturnPattern.ValueTaskOfT:
                writer.AppendLine($"return new global::System.Threading.Tasks.ValueTask({methodCall}.AsTask());");
                break;

            case TestReturnPattern.Task:
                writer.AppendLine($"return new global::System.Threading.Tasks.ValueTask({methodCall});");
                break;

            case TestReturnPattern.Unknown:
                // F# Async, custom awaitables.
                // Wrap in its own block so the temporary local can never collide with a
                // sibling/enclosing declaration when multiple invocations are emitted into
                // the same scope (e.g. the array-argument binding paths). See #6122.
                writer.AppendLine("{");
                writer.Indent();
                writer.AppendLine($"var __tunit_methodResult = {methodCall};");
                writer.AppendLine("if (__tunit_methodResult == null) return default(global::System.Threading.Tasks.ValueTask);");
                writer.AppendLine("return global::TUnit.Core.AsyncConvert.ConvertObject(__tunit_methodResult);");
                writer.Unindent();
                writer.AppendLine("}");
                break;
        }
    }

    private static void GenerateTestDependency(CodeWriter writer, AttributeData attributeData)
    {
        var constructorArgs = attributeData.ConstructorArguments;

        // Extract ProceedOnFailure property value
        var proceedOnFailure = GetProceedOnFailureValue(attributeData);

        // Check if this is a generic DependsOnAttribute<T> - extract the type from the type argument
        ITypeSymbol? genericTypeArgument = null;
        if (attributeData.AttributeClass is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } genericAttr)
        {
            genericTypeArgument = genericAttr.TypeArguments[0];
        }

        // Handle the different constructor overloads of DependsOnAttribute
        if (constructorArgs.Length == 0 && genericTypeArgument != null)
        {
            // DependsOnAttribute<T>() - dependency on all tests in class T
            var className = genericTypeArgument.GloballyQualified();
            var genericArity = genericTypeArgument is INamedTypeSymbol { IsGenericType: true } namedType
                ? namedType.Arity
                : 0;
            writer.AppendLine($"new global::TUnit.Core.TestDependency {{ ClassType = typeof({className}), ClassGenericArity = {genericArity.ToString(CultureInfo.InvariantCulture)}, ProceedOnFailure = {proceedOnFailure.ToString().ToLowerInvariant()} }}");
        }
        else if (constructorArgs.Length == 1)
        {
            var arg = constructorArgs[0];
            if (arg.Type?.Name == "String")
            {
                var testName = SymbolDisplay.FormatLiteral(arg.Value.ToInvariantString() ?? "", quote: true);

                if (genericTypeArgument != null)
                {
                    // DependsOnAttribute<T>(string testName) - dependency on specific test in class T
                    var className = genericTypeArgument.GloballyQualified();
                    var genericArity = genericTypeArgument is INamedTypeSymbol { IsGenericType: true } namedType
                        ? namedType.Arity
                        : 0;
                    writer.AppendLine($"new global::TUnit.Core.TestDependency {{ ClassType = typeof({className}), ClassGenericArity = {genericArity.ToString(CultureInfo.InvariantCulture)}, MethodName = {testName}, ProceedOnFailure = {proceedOnFailure.ToString().ToLowerInvariant()} }}");
                }
                else
                {
                    // DependsOnAttribute(string testName) - dependency on test in same class
                    writer.AppendLine($"new global::TUnit.Core.TestDependency {{ MethodName = {testName}, ProceedOnFailure = {proceedOnFailure.ToString().ToLowerInvariant()} }}");
                }
            }
            else if (arg.Type?.TypeKind == TypeKind.Class || arg.Type?.Name == "Type")
            {
                // DependsOnAttribute(Type testClass) - dependency on all tests in a class
                if (arg.Value is ITypeSymbol classType)
                {
                    var className = classType.GloballyQualified();
                    var genericArity = classType is INamedTypeSymbol { IsGenericType: true } namedType
                        ? namedType.Arity
                        : 0;
                    writer.AppendLine($"new global::TUnit.Core.TestDependency {{ ClassType = typeof({className}), ClassGenericArity = {genericArity.ToString(CultureInfo.InvariantCulture)}, ProceedOnFailure = {proceedOnFailure.ToString().ToLowerInvariant()} }}");
                }
            }
        }
        else if (constructorArgs.Length == 2)
        {
            var firstArg = constructorArgs[0];
            var secondArg = constructorArgs[1];

            if (firstArg.Type?.Name == "String" && secondArg.Type is IArrayTypeSymbol)
            {
                var testName = SymbolDisplay.FormatLiteral(firstArg.Value.ToInvariantString() ?? "", quote: true);

                if (genericTypeArgument != null)
                {
                    // DependsOnAttribute<T>(string testName, Type[] parameterTypes) - dependency on specific test with parameters in class T
                    var className = genericTypeArgument.GloballyQualified();
                    var genericArity = genericTypeArgument is INamedTypeSymbol { IsGenericType: true } namedType
                        ? namedType.Arity
                        : 0;
                    writer.Append($"new global::TUnit.Core.TestDependency {{ ClassType = typeof({className}), ClassGenericArity = {genericArity.ToString(CultureInfo.InvariantCulture)}, MethodName = {testName}");
                }
                else
                {
                    // DependsOnAttribute(string testName, Type[] parameterTypes)
                    writer.Append($"new global::TUnit.Core.TestDependency {{ MethodName = {testName}");
                }

                // Handle parameter types
                if (secondArg.Values.Length > 0)
                {
                    writer.Append(", MethodParameters = new global::System.Type[] { ");
                    for (var i = 0; i < secondArg.Values.Length; i++)
                    {
                        if (secondArg.Values[i].Value is ITypeSymbol paramType)
                        {
                            writer.Append($"typeof({paramType.GloballyQualified()})");
                            if (i < secondArg.Values.Length - 1)
                            {
                                writer.Append(", ");
                            }
                        }
                    }
                    writer.Append(" }");
                }

                writer.AppendLine($", ProceedOnFailure = {proceedOnFailure.ToString().ToLowerInvariant()} }}");
            }
            else if (firstArg.Type?.TypeKind == TypeKind.Class || firstArg.Type?.Name == "Type")
            {
                // DependsOnAttribute(Type testClass, string testName)
                var classType = firstArg.Value as ITypeSymbol;
                var testName = SymbolDisplay.FormatLiteral(secondArg.Value.ToInvariantString() ?? "", quote: true);

                if (classType != null)
                {
                    var className = classType.GloballyQualified();
                    var genericArity = classType is INamedTypeSymbol { IsGenericType: true } namedType
                        ? namedType.Arity
                        : 0;
                    writer.AppendLine($"new global::TUnit.Core.TestDependency {{ ClassType = typeof({className}), ClassGenericArity = {genericArity.ToString(CultureInfo.InvariantCulture)}, MethodName = {testName}, ProceedOnFailure = {proceedOnFailure.ToString().ToLowerInvariant()} }}");
                }
            }
        }
        else if (constructorArgs.Length == 3)
        {
            // DependsOnAttribute(Type testClass, string testName, Type[] parameterTypes)
            var classType = constructorArgs[0].Value as ITypeSymbol;
            var testName = SymbolDisplay.FormatLiteral(constructorArgs[1].Value.ToInvariantString() ?? "", quote: true);

            if (classType != null)
            {
                var className = classType.GloballyQualified();
                var genericArity = classType is INamedTypeSymbol { IsGenericType: true } namedType
                    ? namedType.Arity
                    : 0;
                writer.Append($"new global::TUnit.Core.TestDependency {{ ClassType = typeof({className}), ClassGenericArity = {genericArity.ToString(CultureInfo.InvariantCulture)}, MethodName = {testName}");

                // Handle parameter types
                var paramTypesArg = constructorArgs[2];
                if (paramTypesArg.Values.Length > 0)
                {
                    writer.Append(", MethodParameters = new global::System.Type[] { ");
                    for (var i = 0; i < paramTypesArg.Values.Length; i++)
                    {
                        if (paramTypesArg.Values[i].Value is ITypeSymbol paramType)
                        {
                            writer.Append($"typeof({paramType.GloballyQualified()})");
                            if (i < paramTypesArg.Values.Length - 1)
                            {
                                writer.Append(", ");
                            }
                        }
                    }
                    writer.Append(" }");
                }

                writer.AppendLine($", ProceedOnFailure = {proceedOnFailure.ToString().ToLowerInvariant()} }}");
            }
        }
    }

    private static bool GetProceedOnFailureValue(AttributeData attributeData)
    {
        // Look for ProceedOnFailure property in named arguments
        foreach (var namedArg in attributeData.NamedArguments)
        {
            if (namedArg is { Key: "ProceedOnFailure", Value.Value: bool proceedOnFailure })
            {
                return proceedOnFailure;
            }
        }

        // Default value is false
        return false;
    }

    private static bool IsMethodHiding(IMethodSymbol derivedMethod, IMethodSymbol baseMethod)
    {
        // Must have same name
        if (derivedMethod.Name != baseMethod.Name || derivedMethod.Arity != baseMethod.Arity)
        {
            return false;
        }

        // Must NOT be an override (overrides are different from hiding)
        if (derivedMethod.IsOverride)
        {
            return false;
        }

        // Must have matching parameters
        if (derivedMethod.Parameters.Length != baseMethod.Parameters.Length)
        {
            return false;
        }

        for (var i = 0; i < derivedMethod.Parameters.Length; i++)
        {
            if ((derivedMethod.Parameters[i].RefKind == RefKind.None) != (baseMethod.Parameters[i].RefKind == RefKind.None)
                || !HaveSameSignatureType(derivedMethod.Parameters[i].Type, baseMethod.Parameters[i].Type))
            {
                return false;
            }
        }

        // Derived method's containing type must be derived from base method's containing type
        var derivedType = derivedMethod.ContainingType;
        var baseType = baseMethod.ContainingType;

        // Can't hide yourself
        if (SymbolEqualityComparer.Default.Equals(derivedType.OriginalDefinition, baseType.OriginalDefinition))
        {
            return false;
        }

        // Check if derived type inherits from base type
        var current = derivedType.BaseType;
        while (current is not null && current.SpecialType != SpecialType.System_Object)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseType.OriginalDefinition))
            {
                return true;
            }
            current = current.BaseType;
        }

        return false;
    }

    private static bool HaveSameSignatureType(ITypeSymbol derivedType, ITypeSymbol baseType)
    {
        if (SymbolEqualityComparer.Default.Equals(derivedType, baseType))
        {
            return true;
        }

        // dynamic is emitted as System.Object, including inside compound parameter types.
        if ((derivedType.TypeKind == TypeKind.Dynamic && baseType.SpecialType == SpecialType.System_Object)
            || (baseType.TypeKind == TypeKind.Dynamic && derivedType.SpecialType == SpecialType.System_Object))
        {
            return true;
        }

        if (derivedType is ITypeParameterSymbol derivedParameter && baseType is ITypeParameterSymbol baseParameter)
        {
            return derivedParameter.TypeParameterKind == TypeParameterKind.Method
                && baseParameter.TypeParameterKind == TypeParameterKind.Method
                && derivedParameter.Ordinal == baseParameter.Ordinal;
        }

        if (derivedType is IArrayTypeSymbol derivedArray && baseType is IArrayTypeSymbol baseArray)
        {
            return derivedArray.Rank == baseArray.Rank
                && HaveSameSignatureType(derivedArray.ElementType, baseArray.ElementType);
        }

        if (derivedType is IPointerTypeSymbol derivedPointer && baseType is IPointerTypeSymbol basePointer)
        {
            return HaveSameSignatureType(derivedPointer.PointedAtType, basePointer.PointedAtType);
        }

        if (derivedType is not INamedTypeSymbol derivedNamed || baseType is not INamedTypeSymbol baseNamed
            || !SymbolEqualityComparer.Default.Equals(derivedNamed.OriginalDefinition, baseNamed.OriginalDefinition))
        {
            return false;
        }

        if (derivedNamed.ContainingType != null && baseNamed.ContainingType != null
            && !HaveSameSignatureType(derivedNamed.ContainingType, baseNamed.ContainingType))
        {
            return false;
        }

        for (var i = 0; i < derivedNamed.TypeArguments.Length; i++)
        {
            if (!HaveSameSignatureType(derivedNamed.TypeArguments[i], baseNamed.TypeArguments[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static List<IMethodSymbol> CollectInheritedTestMethods(INamedTypeSymbol derivedClass)
    {
        var allMethods = derivedClass.GetMembersIncludingBase()
            .OfType<IMethodSymbol>()
            .ToArray();

        var result = new List<IMethodSymbol>();
        foreach (var method in allMethods)
        {
            if (!method.GetAttributes().Any(attr => attr.IsTestAttribute())
                || SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, derivedClass.OriginalDefinition))
            {
                continue;
            }

            // Include undecorated overrides and declarations in intermediate bases.
            // Only non-override hiding requires an explicit [Test] attribute.
            var isSuppressed = allMethods.Any(derived => OverridesMethod(derived, method)
                || (derived.GetAttributes().Any(attr => attr.IsTestAttribute()) && IsMethodHiding(derived, method)));

            if (!isSuppressed)
            {
                result.Add(method);
            }
        }

        return result;
    }

    private static bool OverridesMethod(IMethodSymbol candidate, IMethodSymbol baseMethod)
    {
        for (var overridden = candidate.OverriddenMethod; overridden != null; overridden = overridden.OverriddenMethod)
        {
            if (SymbolEqualityComparer.Default.Equals(overridden, baseMethod))
            {
                return true;
            }
        }

        return false;
    }

    private static IMethodSymbol? FindConcreteMethodImplementation(INamedTypeSymbol derivedClass, IMethodSymbol baseMethod)
    {
        // Look for a method in the derived class that overrides or implements the base method
        var candidateMethods = derivedClass.GetMembers(baseMethod.Name).OfType<IMethodSymbol>();

        foreach (var candidate in candidateMethods)
        {
            // Check if this method is an override or implementation of the base method
            if (OverridesMethod(candidate, baseMethod))
            {
                return candidate;
            }

            // For abstract methods, also check if signatures match (same name and parameters)
            if (baseMethod.IsAbstract && candidate.Name == baseMethod.Name)
            {
                if (ParametersMatch(candidate.Parameters, baseMethod.Parameters))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static bool ParametersMatch(ImmutableArray<IParameterSymbol> params1, ImmutableArray<IParameterSymbol> params2)
    {
        if (params1.Length != params2.Length)
        {
            return false;
        }

        for (var i = 0; i < params1.Length; i++)
        {
            // For generic types, we need to consider that T in base class becomes concrete type in derived class
            if (!TypesMatchForInheritance(params1[i].Type, params2[i].Type))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TypesMatchForInheritance(ITypeSymbol derivedType, ITypeSymbol baseType)
    {
        // If both types are the same, they match
        if (SymbolEqualityComparer.Default.Equals(derivedType, baseType))
        {
            return true;
        }

        // If base type is a type parameter, it can match any concrete type in derived class
        if (baseType.TypeKind == TypeKind.TypeParameter)
        {
            return true;
        }

        return false;
    }

    private static TestSourceLocation GetTestMethodSourceLocation(
        MethodDeclarationSyntax methodSyntax,
        AttributeData testAttribute)
    {
        var attrFilePath = testAttribute.ConstructorArguments.ElementAtOrDefault(0).Value.ToInvariantString();
        var attrLineNumber = (int?)testAttribute.ConstructorArguments.ElementAtOrDefault(1).Value ?? 0;

        var methodLocation = methodSyntax.GetLocation();
        if (methodLocation.IsInSource)
        {
            return CreateSourceLocation(
                methodLocation.GetLineSpan(),
                !string.IsNullOrEmpty(attrFilePath) ? attrFilePath! : methodLocation.SourceTree?.FilePath ?? methodSyntax.SyntaxTree.FilePath ?? "");
        }

        return CreateFallbackSourceLocation(
            !string.IsNullOrEmpty(attrFilePath) ? attrFilePath! : methodSyntax.SyntaxTree.FilePath ?? "",
            attrLineNumber);
    }

    private static TestSourceLocation GetTestMethodSourceLocation(
        IMethodSymbol method,
        AttributeData testAttribute,
        ClassDeclarationSyntax classSyntax)
    {
        var attrFilePath = testAttribute.ConstructorArguments.ElementAtOrDefault(0).Value.ToInvariantString();
        var attrLineNumber = (int?)testAttribute.ConstructorArguments.ElementAtOrDefault(1).Value ?? 0;

        var methodLocation = method.Locations.FirstOrDefault();
        if (methodLocation != null && methodLocation.IsInSource)
        {
            return CreateSourceLocation(
                methodLocation.GetLineSpan(),
                !string.IsNullOrEmpty(attrFilePath) ? attrFilePath! : methodLocation.SourceTree?.FilePath ?? "");
        }

        // The base method lives in a referenced assembly (cross-project inheritance), so its symbol
        // has no source location in this compilation. The [Test] attribute's CallerFilePath and
        // CallerLineNumber were baked at the base method declaration, so they remain the correct
        // pointer to the test. We deliberately do NOT fall back to the derived class's syntax span:
        // that pairs the base file path with the derived class's line range, sending the source view
        // to unrelated lines in the base file.
        if (!string.IsNullOrEmpty(attrFilePath))
        {
            return CreateFallbackSourceLocation(attrFilePath!, attrLineNumber);
        }

        var classLocation = classSyntax.GetLocation();
        if (classLocation.IsInSource)
        {
            return CreateSourceLocation(
                classLocation.GetLineSpan(),
                classLocation.SourceTree?.FilePath ?? classSyntax.SyntaxTree.FilePath ?? "");
        }

        return CreateFallbackSourceLocation(
            classSyntax.SyntaxTree.FilePath ?? "",
            attrLineNumber);
    }

    private static TestSourceLocation CreateSourceLocation(FileLinePositionSpan lineSpan, string filePath)
    {
        // Roslyn reports zero-based line/character positions; TUnit stores user-facing source
        // coordinates as one-based values alongside the existing LineNumber convention.
        return new TestSourceLocation(
            filePath,
            lineSpan.StartLinePosition.Line + 1,
            lineSpan.StartLinePosition.Character + 1,
            lineSpan.EndLinePosition.Line + 1,
            lineSpan.EndLinePosition.Character + 1);
    }

    private static TestSourceLocation CreateFallbackSourceLocation(string filePath, int lineNumber)
    {
        // Exact Roslyn span data was unavailable. Preserve any caller-supplied start line, and
        // use zero-valued columns to indicate that the precise character range could not be determined.
        var resolvedLineNumber = lineNumber > 0 ? lineNumber : 0;
        return new TestSourceLocation(filePath, resolvedLineNumber, 0, resolvedLineNumber, 0);
    }

    /// <summary>
    /// Source coordinates for a discovered test.
    /// Line and column values use one-based numbering; zero-valued columns indicate that the
    /// precise character span could not be determined for the fallback location.
    /// </summary>
    private readonly record struct TestSourceLocation(
        string FilePath,
        int LineNumber,
        int StartColumnNumber,
        int EndLineNumber,
        int EndColumnNumber);

    private static void GenerateReflectionFieldAccessors(CodeWriter writer, INamedTypeSymbol typeSymbol)
    {
        // Find all init-only properties with data source attributes
        var initOnlyPropertiesWithDataSources = new List<IPropertySymbol>();

        var currentType = typeSymbol;
        while (currentType != null)
        {
            foreach (var member in currentType.GetMembers())
            {
                if (member is IPropertySymbol { DeclaredAccessibility: Accessibility.Public, SetMethod: { DeclaredAccessibility: Accessibility.Public, IsInitOnly: true }, IsStatic: false } property)
                {
                    var dataSourceAttr = property.GetAttributes()
                        .FirstOrDefault(a => DataSourceAttributeHelper.IsDataSourceAttribute(a.AttributeClass));

                    if (dataSourceAttr != null)
                    {
                        initOnlyPropertiesWithDataSources.Add(property);
                    }
                }
            }
            currentType = currentType.BaseType;
        }

        // Generate UnsafeAccessor methods for init-only properties (only on .NET 8+)
        // Skip for generic types since UnsafeAccessor doesn't work with open generic types
        var nonGenericProperties = initOnlyPropertiesWithDataSources
            .Where(p => !p.ContainingType.IsGenericType)
            .ToArray();

        if (nonGenericProperties.Any())
        {
            writer.AppendLine("#if NET8_0_OR_GREATER");
            foreach (var property in nonGenericProperties)
            {
                var backingFieldName = $"<{property.Name}>k__BackingField";
                var propertyType = property.Type.GloballyQualified();
                // Use the property's containing type for the UnsafeAccessor, not the derived class
                var containingTypeName = property.ContainingType.GloballyQualified();

                writer.AppendLine($"[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = \"{backingFieldName}\")]");
                writer.AppendLine($"private static extern ref {propertyType} Get{property.Name}BackingField({containingTypeName} instance);");
                writer.AppendLine();
            }
            writer.AppendLine("#endif");
        }
    }

    private static string BuildTypeKey(IEnumerable<ITypeSymbol> types)
    {
        var typesList = types as IList<ITypeSymbol> ?? types.ToArray();
        if (typesList.Count == 0)
        {
            return string.Empty;
        }

        var formattedTypes = new string[typesList.Count];
        for (var i = 0; i < typesList.Count; i++)
        {
            formattedTypes[i] = typesList[i].ToDisplayString(DisplayFormats.FullyQualifiedGenericWithoutGlobalPrefix);
        }
        return string.Join(',', formattedTypes);
    }

    private static bool ValidateClassTypeConstraints(INamedTypeSymbol classSymbol, ITypeSymbol[] typeArguments, Compilation compilation)
    {
        var typeParams = classSymbol.TypeParameters;

        // A pointer cannot be a type argument: C<int*> would not compile (CS0306), and reflection mode's
        // MakeGenericType throws, so it fails with the same fallback message (#7222)
        return typeParams.Length == typeArguments.Length
            && !typeArguments.Any(static t => t.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
            && !HasConstraintViolation(typeParams, typeArguments, compilation);
    }

    private static ITypeSymbol SubstituteTypeParameters(ITypeSymbol type, ImmutableArray<ITypeParameterSymbol> typeParams, ITypeSymbol[] typeArguments, Compilation? compilation = null)
    {
        // An array of a type parameter (e.g. the U[] in IEnumerable<U[]>): substitute the element type.
        // Building the new array type needs the compilation.
        if (type is IArrayTypeSymbol arrayType && compilation != null)
        {
            var substitutedElement = SubstituteTypeParameters(arrayType.ElementType, typeParams, typeArguments, compilation);
            return SymbolEqualityComparer.Default.Equals(substitutedElement, arrayType.ElementType)
                ? type
                : compilation.CreateArrayTypeSymbol(substitutedElement, arrayType.Rank);
        }

        // If the type is a type parameter, substitute it with the corresponding type argument
        if (type is ITypeParameterSymbol typeParam)
        {
            for (var i = 0; i < typeParams.Length; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(typeParams[i], typeParam))
                {
                    return typeArguments[i];
                }
            }
            return type;
        }

        // If the type is a named type with type arguments (e.g., IComparable<T>), substitute recursively.
        // A nested type's TypeArguments are only its own, so its containing type (the Outer<U> of
        // Outer<U>.IOut<string>) is substituted separately.
        if (type is INamedTypeSymbol namedType)
        {
            var originalTypeArgs = namedType.TypeArguments;
            var newTypeArgs = new ITypeSymbol[originalTypeArgs.Length];
            var anyChanged = false;

            for (var i = 0; i < originalTypeArgs.Length; i++)
            {
                newTypeArgs[i] = SubstituteTypeParameters(originalTypeArgs[i], typeParams, typeArguments, compilation);
                if (!SymbolEqualityComparer.Default.Equals(newTypeArgs[i], originalTypeArgs[i]))
                {
                    anyChanged = true;
                }
            }

            if (namedType.ContainingType is { } containingType
                && SubstituteTypeParameters(containingType, typeParams, typeArguments, compilation) is INamedTypeSymbol substitutedContaining
                && !SymbolEqualityComparer.Default.Equals(substitutedContaining, containingType))
            {
                foreach (var member in substitutedContaining.GetTypeMembers(namedType.Name, namedType.Arity))
                {
                    if (SymbolEqualityComparer.Default.Equals(member.OriginalDefinition, namedType.OriginalDefinition))
                    {
                        return namedType.Arity > 0 ? member.Construct(newTypeArgs) : member;
                    }
                }

                return type;
            }

            if (anyChanged)
            {
                // ConstructedFrom keeps the containing type's type arguments.
                return namedType.ConstructedFrom.Construct(newTypeArgs);
            }
        }

        return type;
    }

    /// <summary>
    /// Whether <paramref name="type"/> satisfies the base type or interface constraint
    /// <paramref name="constraint"/> under C# rules: an identity, implicit reference or boxing
    /// conversion. This accepts variant interfaces (for example, <c>List&lt;string&gt;</c> for
    /// <c>IEnumerable&lt;object&gt;</c>), as C# and reflection's <c>IsAssignableFrom</c> do.
    /// </summary>
    private static bool SatisfiesTypeConstraint(ITypeSymbol type, ITypeSymbol constraint, Compilation compilation)
    {
        if (SymbolEqualityComparer.Default.Equals(type, constraint))
        {
            return true;
        }

        // A constraint accepts a boxing conversion only from a non-nullable value type: int? boxes to
        // IComparable, but Run<int?>() with 'where T : IComparable' is CS0313, and reflection mode rejects it too.
        var isNullableValueType = type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

        if (compilation is CSharpCompilation csharpCompilation)
        {
            var conversion = csharpCompilation.ClassifyConversion(type, constraint);
            return conversion.Exists
                && conversion.IsImplicit
                && (conversion.IsIdentity || conversion.IsReference || (conversion.IsBoxing && !isNullableValueType));
        }

        var commonConversion = compilation.ClassifyCommonConversion(type, constraint);
        return commonConversion.Exists
            && commonConversion.IsImplicit
            && !commonConversion.IsUserDefined
            && (commonConversion.IsIdentity || commonConversion.IsReference || (type.IsValueType && !isNullableValueType && !constraint.IsValueType));
    }

    /// <summary>
    /// Whether a row's inferred type arguments are <paramref name="expected"/>. A row whose types
    /// cannot be inferred is kept, as before.
    /// </summary>
    private static bool InferredTypesMatch(ITypeSymbol[]? inferred, ITypeSymbol[] expected)
    {
        if (inferred is not { Length: > 0 })
        {
            return true;
        }

        return ((IEnumerable<ITypeSymbol>)inferred).SequenceEqual(expected, SymbolEqualityComparer.Default);
    }

    /// <summary>
    /// Whether <paramref name="type"/> satisfies a <c>new()</c> constraint: a value type, or a
    /// non-abstract class with a public parameterless constructor.
    /// </summary>
    private static bool SatisfiesConstructorConstraint(ITypeSymbol type)
    {
        if (type.IsValueType)
        {
            return true;
        }

        return type is INamedTypeSymbol { IsAbstract: false, TypeKind: TypeKind.Class } named
            && named.InstanceConstructors.Any(static c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public);
    }

    /// <summary>
    /// True when an [Arguments] attribute carries its <c>params object?[]</c> constructor argument as an array.
    /// A typed <c>[Arguments&lt;T[]&gt;]</c> row also has one array constructor argument, but it is a single
    /// <c>T[]</c> value whose type the typed-row inference reads, so it is excluded.
    /// </summary>
    private static bool HasArgumentsArray(AttributeData argAttr) =>
        argAttr.AttributeClass is { IsGenericType: false }
        && argAttr.ConstructorArguments is [{ Kind: TypedConstantKind.Array }];

    /// <summary>
    /// True for <c>[Arguments(null)]</c>: a null params array, which ArgumentsAttribute stores as one null value.
    /// Call only after <see cref="HasArgumentsArray"/> returns true.
    /// </summary>
    private static bool IsNullArgumentsArray(AttributeData argAttr) => argAttr.ConstructorArguments[0].IsNull;

    /// <summary>
    /// The constructor a class-level data row binds to when inferring the class's type arguments: the public one
    /// marked <c>[TestConstructor]</c>, which the rows are for, else the first public instance constructor in
    /// declaration order, else null. This matches reflection mode's
    /// <c>ReflectionGenericTypeResolver.FindRowConstructor</c>, whose <c>GetConstructors()</c> returns the public constructors in metadata
    /// (declaration) order, a C# primary constructor included (#7361, #7209).
    /// </summary>
    private static IMethodSymbol? GetClassRowConstructor(INamedTypeSymbol classSymbol)
    {
        var constructors = GetRowConstructors(classSymbol);
        var index = ConstructorRowInference.SelectWithoutRow(constructors.Shapes);
        return index >= 0 ? constructors.Infos[index] : null;
    }

    /// <summary>
    /// True for a class-level [Arguments] row whose values all bind to constructor parameters that do not
    /// use the class's type parameters, as <c>[Arguments(42)]</c> on <c>C&lt;T&gt;(int number)</c>, or that has
    /// no values. Such a
    /// row supplies no class type argument, so the method rows infer them, and the row only supplies the
    /// constructor arguments (#7209). Mirrors <c>ReflectionTestDataCollector.ClassRowSuppliesNoTypeArguments</c>.
    /// </summary>
    /// <param name="includePartialRows">Also return true when a bound constructor parameter leaves
    /// any class type parameter unmentioned. Such rows supply constructor values on method-inferred
    /// classes; only complete constructor sets take precedence over method-source inference.</param>
    private static bool ClassRowSuppliesNoTypeArguments(INamedTypeSymbol classSymbol, AttributeData argAttr, Compilation compilation, bool includePartialRows = false)
    {
        // Any other class source's rows bind a public constructor chosen by their value count, which is known only at run
        // time. When no public constructor parameter mentions a class type parameter, none of its rows can supply one, so
        // the source only supplies constructor values, like a type-free [Arguments] row (#7358).
        if (argAttr.AttributeClass is not { } attributeClass || !DataSourceAttributeHelper.IsArguments(attributeClass))
        {
            return NoPublicConstructorMentionsClassTypeParameter(classSymbol);
        }

        int valueCount;
        if (argAttr.AttributeClass is { IsGenericType: true, TypeArguments.Length: 1 })
        {
            valueCount = 1;
        }
        else if (!HasArgumentsArray(argAttr))
        {
            return false;
        }
        else
        {
            // [Arguments(null)] passes one null value
            valueCount = IsNullArgumentsArray(argAttr) ? 1 : argAttr.ConstructorArguments[0].Values.Length;
        }

        var primaryConstructor = GetClassRowConstructor(classSymbol,
            HasArgumentsArray(argAttr) && !IsNullArgumentsArray(argAttr) ? DescribeRow(argAttr.ConstructorArguments[0].Values, compilation) : null,
            compilation);

        if (primaryConstructor is null)
        {
            return false;
        }

        var boundCount = Math.Min(valueCount, primaryConstructor.Parameters.Length);
        var hasClassTypeParameter = false;
        for (var i = 0; i < boundCount; i++)
        {
            hasClassTypeParameter |= ContainsClassTypeParameter(primaryConstructor.Parameters[i].Type, classSymbol);
        }

        if (includePartialRows && classSymbol.TypeParameters.Any(typeParameter =>
                !primaryConstructor.Parameters.Take(boundCount).Any(parameter => ContainsTypeParameter(parameter.Type, typeParameter))))
        {
            return !hasClassTypeParameter || !ClassRowHasValueTypeFallback(classSymbol, argAttr, compilation);
        }

        return GenericClassInferencePolicy.ClassRowSuppliesNoTypeArguments(
            valueCount: valueCount, boundCount: boundCount, hasClassTypeParameter: hasClassTypeParameter);
    }

    /// <summary>Mirrors reflection's <c>NoPublicConstructorMentionsClassTypeParameter</c>.</summary>
    private static bool NoPublicConstructorMentionsClassTypeParameter(INamedTypeSymbol classSymbol)
    {
        var anyPublic = false;
        foreach (var constructor in classSymbol.InstanceConstructors)
        {
            if (constructor.DeclaredAccessibility != Accessibility.Public)
            {
                continue;
            }

            anyPublic = true;
            if (constructor.Parameters.Any(parameter => ContainsClassTypeParameter(parameter.Type, classSymbol)))
            {
                return false;
            }
        }

        return anyPublic;
    }

    // Reflection's row-value fallback can close a partial constructor row when each class
    // parameter has a corresponding non-null value and the resulting class satisfies its constraints.
    // Type-free rows retain their existing policy.
    private static bool ClassRowHasValueTypeFallback(INamedTypeSymbol classSymbol, AttributeData attribute, Compilation compilation)
    {
        return HasArgumentsArray(attribute) && !IsNullArgumentsArray(attribute)
            && attribute.ConstructorArguments[0].Values.Length >= classSymbol.TypeParameters.Length
            && attribute.ConstructorArguments[0].Values.Take(classSymbol.TypeParameters.Length)
                .All(value => !value.IsNull && value.Type is not null)
            && ValidateClassTypeConstraints(classSymbol, attribute.ConstructorArguments[0].Values
                .Take(classSymbol.TypeParameters.Length).Select(value => value.Type!).ToArray(), compilation);
    }

    private static bool ContainsTypeParameter(ITypeSymbol type, ITypeParameterSymbol parameter) => type switch
    {
        ITypeParameterSymbol typeParameter => SymbolEqualityComparer.Default.Equals(typeParameter, parameter),
        IArrayTypeSymbol array => ContainsTypeParameter(array.ElementType, parameter),
        INamedTypeSymbol named => named.TypeArguments.Any(argument => ContainsTypeParameter(argument, parameter)),
        _ => false
    };

    /// <param name="nullArgumentsArrayInfersObject">
    /// False when [GenerateGenericTest] or a class-level data source supplies the class type arguments: an
    /// [Arguments(null)] row then infers no type and runs on those instantiations. A class row whose values go
    /// to no type parameter supplies none (#7209). True otherwise, so the
    /// row's one null value infers object like any other null value instead of being dropped (#7141).
    /// </param>
    private static ITypeSymbol[]? InferClassTypesFromMethodArguments(INamedTypeSymbol classSymbol, IMethodSymbol methodSymbol, AttributeData argAttr, Compilation compilation, bool nullArgumentsArrayInfersObject)
    {
        if (argAttr.ConstructorArguments.Length == 0)
        {
            return null;
        }

        var inferredTypes = new Dictionary<string, ITypeSymbol>();
        var classTypeParameters = classSymbol.TypeParameters;

        if (!HasArgumentsArray(argAttr))
        {
            return null;
        }

        // [Arguments(null)] passes a null array, which ArgumentsAttribute stores as one null value (as in reflection mode)
        if (IsNullArgumentsArray(argAttr))
        {
            if (nullArgumentsArrayInfersObject
                && classTypeParameters.Length == 1
                && GetDataParameters(methodSymbol) is [var firstDataParameter, ..]
                // A by-reference parameter cannot be passed the row's value, and reflection mode infers
                // nothing for it (its type is T&, not T), so the row stays without an instantiation.
                && firstDataParameter.RefKind == RefKind.None
                && firstDataParameter.Type is ITypeParameterSymbol { DeclaringMethod: null } nullTypeParam
                && SymbolEqualityComparer.Default.Equals(nullTypeParam, classTypeParameters[0]))
            {
                return [compilation.GetSpecialType(SpecialType.System_Object)];
            }

            return null;
        }

        var argumentValues = argAttr.ConstructorArguments[0].Values;
        // The engine supplies CancellationToken parameters, so the row's values bind to the others.
        var methodParams = GetDataParameters(methodSymbol);

        // For each value in the params array
        for (var argIndex = 0; argIndex < argumentValues.Length && argIndex < methodParams.Length; argIndex++)
        {
            var methodParam = methodParams[argIndex];
            var argValue = argumentValues[argIndex];

            // Check if the method parameter type is a class generic type parameter
            if (methodParam.Type is ITypeParameterSymbol { DeclaringMethod: null } typeParam)
            {
                // This is a class type parameter
                var paramName = typeParam.Name;

                // The argument value's type tells us what the generic type should be
                ITypeSymbol? argType = null;

                if (argValue.Type != null)
                {
                    argType = argValue.Type;
                }
                else if (argValue.Value != null)
                {
                    // For literal values, infer type from the value
                    var value = argValue.Value;
                    argType = InferTypeFromValue(value, compilation);
                }

                if (argType != null && !inferredTypes.ContainsKey(paramName))
                {
                    inferredTypes[paramName] = argType;
                }
            }
            // Also handle generic types that contain class type parameters (e.g., List<T> where T is a class type parameter)
            else if (ContainsClassTypeParameter(methodParam.Type, classSymbol))
            {
                // Extract the concrete type and map it to the type parameter
                if (argValue.Type != null)
                {
                    MapGenericTypeArguments(methodParam.Type, argValue.Type, inferredTypes);
                }
            }
        }

        // Check if we've inferred all required type parameters
        if (inferredTypes.Count == 0)
        {
            return null;
        }

        // Build the result array in the correct order
        var result = new ITypeSymbol[classTypeParameters.Length];
        for (var i = 0; i < classTypeParameters.Length; i++)
        {
            var paramName = classTypeParameters[i].Name;
            if (inferredTypes.TryGetValue(paramName, out var inferredType))
            {
                result[i] = inferredType;
            }
            else
            {
                // Could not infer this type parameter
                return null;
            }
        }

        return result;
    }

    private static bool ContainsClassTypeParameter(ITypeSymbol type, INamedTypeSymbol classSymbol)
    {
        if (type is ITypeParameterSymbol { DeclaringMethod: null })
        {
            return true;
        }

        if (type is INamedTypeSymbol { IsGenericType: true } namedType)
        {
            return namedType.TypeArguments.Any(ta => ContainsClassTypeParameter(ta, classSymbol));
        }

        if (type is IArrayTypeSymbol arrayType)
        {
            return ContainsClassTypeParameter(arrayType.ElementType, classSymbol);
        }

        return false;
    }

    private static void MapGenericTypeArguments(ITypeSymbol paramType, ITypeSymbol argType, Dictionary<string, ITypeSymbol> inferredTypes)
    {
        if (paramType is ITypeParameterSymbol { DeclaringMethod: null } typeParam)
        {
            if (!inferredTypes.ContainsKey(typeParam.Name))
            {
                inferredTypes[typeParam.Name] = argType;
            }
        }
        else if (paramType is INamedTypeSymbol { IsGenericType: true } paramNamedType)
        {
            // The argument's own type when it matches, else an interface it implements (e.g. IEnumerable<T>
            // given a string[]), as reflection mode's InferGenericTypeMapping does
            var argNamedType = argType is INamedTypeSymbol { IsGenericType: true } named
                               && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, paramNamedType.OriginalDefinition)
                ? named
                : argType.AllInterfaces.FirstOrDefault(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, paramNamedType.OriginalDefinition));

            if (argNamedType == null)
            {
                return;
            }

            // Map type arguments recursively
            for (var i = 0; i < paramNamedType.TypeArguments.Length && i < argNamedType.TypeArguments.Length; i++)
            {
                MapGenericTypeArguments(paramNamedType.TypeArguments[i], argNamedType.TypeArguments[i], inferredTypes);
            }
        }
        // T[] given an array infers T from its element type, as in reflection mode
        else if (paramType is IArrayTypeSymbol paramArrayType && argType is IArrayTypeSymbol argArrayType)
        {
            MapGenericTypeArguments(paramArrayType.ElementType, argArrayType.ElementType, inferredTypes);
        }
    }

    private static ITypeSymbol? InferTypeFromValue(object value, Compilation compilation)
    {
        return value switch
        {
            int => compilation?.GetSpecialType(SpecialType.System_Int32),
            string => compilation?.GetSpecialType(SpecialType.System_String),
            bool => compilation?.GetSpecialType(SpecialType.System_Boolean),
            double => compilation?.GetSpecialType(SpecialType.System_Double),
            float => compilation?.GetSpecialType(SpecialType.System_Single),
            long => compilation?.GetSpecialType(SpecialType.System_Int64),
            byte => compilation?.GetSpecialType(SpecialType.System_Byte),
            char => compilation?.GetSpecialType(SpecialType.System_Char),
            decimal => compilation?.GetSpecialType(SpecialType.System_Decimal),
            ITypeSymbol => compilation?.GetTypeByMetadataName("System.Type"),
            _ => null
        };
    }

    private static ITypeSymbol[]? InferTypesFromClassArgumentsAttribute(INamedTypeSymbol classSymbol, AttributeData argAttr, Compilation compilation)
    {
        if (argAttr.ConstructorArguments.Length == 0)
        {
            return null;
        }

        var inferredTypes = new Dictionary<string, ITypeSymbol>();
        var typeParameters = classSymbol.TypeParameters;

        ImmutableArray<TypedConstant> argumentValues;
        // The declared type of an [Arguments<T>(null)] row, which its null value infers
        ITypeSymbol? declaredNullValueType = null;
        if (argAttr.AttributeClass is { IsGenericType: true, TypeArguments.Length: 1 } genericArgumentsAttribute)
        {
            // [Arguments<T>(value)] is a class row of one value, as reflection mode reads it. A null value
            // infers the declared T, as reflection mode does.
            if (argAttr.ConstructorArguments[0].IsNull)
            {
                declaredNullValueType = genericArgumentsAttribute.TypeArguments[0];
            }

            argumentValues = ImmutableArray.Create(argAttr.ConstructorArguments[0]);
        }
        // [Arguments(null)] passes one null value, from which no class type can be inferred (as in reflection mode)
        else if (!HasArgumentsArray(argAttr) || IsNullArgumentsArray(argAttr))
        {
            return null;
        }
        else
        {
            argumentValues = argAttr.ConstructorArguments[0].Values;
        }

        var row = DescribeRow(argumentValues, compilation);

        if (declaredNullValueType != null)
        {
            // The null value binds to the constructor's first parameter, so its declared type is mapped through
            // that parameter's type: [Arguments<string[]>(null)] on C<T>(T[] values) infers T as string, as
            // reflection mode infers it. A class with more than one type parameter cannot be inferred from one value.
            if (typeParameters.Length != 1
                || GetClassRowConstructor(classSymbol, row, compilation) is not { Parameters: [var firstParameter, ..] })
            {
                return null;
            }

            var nullValueTypeArgument = MatchTypeParameter(firstParameter.Type, declaredNullValueType, typeParameters[0]);
            return nullValueTypeArgument == null ? null : [nullValueTypeArgument];
        }

        // The constructor the row fits and the types it infers through it, by the rule reflection mode shares
        // (ConstructorRowInference, #7365): T takes a value's type, T[] its element type and List<T> its type argument
        // (#7223), and a repeated bare T the type the other values convert to ([Arguments(1, 2L)] on
        // C<T>(T first, T second) infers long, #7366). A bare T that only untyped nulls bind is object.
        var selection = SelectClassRowConstructor(classSymbol, row, compilation);
        if (selection.IsComplete)
        {
            return selection.TypeArguments!.Select(static t => t!).ToArray();
        }

        // Match reflection's row-value fallback for partial constructor inference. Rows that
        // bind no class parameter still rely on method rows, as before.
        if (selection.TypeArguments?.Any(static t => t is not null) == true && ClassRowHasValueTypeFallback(classSymbol, argAttr, compilation))
        {
            return argumentValues.Take(typeParameters.Length).Select(value => value.Type!).ToArray();
        }

        return null;
    }

    private static bool MentionsTypeParameter(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => true,
        IArrayTypeSymbol array => MentionsTypeParameter(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.Any(MentionsTypeParameter),
        _ => false
    };

    /// <summary>
    /// The type that <paramref name="typeParameter"/> takes when a value of <paramref name="declaredType"/> binds to a
    /// parameter of <paramref name="parameterType"/>: the declared type itself for a parameter of type T, its element
    /// type for T[], and the matching type argument for a constructed generic such as List&lt;T&gt;. Null when the
    /// parameter type does not mention the type parameter or the declared type does not have its shape. Reflection
    /// mode maps the declared type of an [Arguments&lt;T&gt;(null)] class row the same way.
    /// </summary>
    private static ITypeSymbol? MatchTypeParameter(ITypeSymbol parameterType, ITypeSymbol declaredType, ITypeParameterSymbol typeParameter)
    {
        if (parameterType is ITypeParameterSymbol parameterTypeParameter)
        {
            return SymbolEqualityComparer.Default.Equals(parameterTypeParameter, typeParameter) ? declaredType : null;
        }

        if (parameterType is IArrayTypeSymbol parameterArray)
        {
            return declaredType is IArrayTypeSymbol declaredArray && declaredArray.Rank == parameterArray.Rank
                ? MatchTypeParameter(parameterArray.ElementType, declaredArray.ElementType, typeParameter)
                : null;
        }

        if (parameterType is INamedTypeSymbol { IsGenericType: true } parameterNamed
            && declaredType is INamedTypeSymbol { IsGenericType: true } declaredNamed
            && SymbolEqualityComparer.Default.Equals(parameterNamed.OriginalDefinition, declaredNamed.OriginalDefinition))
        {
            var parameterTypeArguments = parameterNamed.TypeArguments;
            var declaredTypeArguments = declaredNamed.TypeArguments;
            for (var i = 0; i < parameterTypeArguments.Length; i++)
            {
                if (MatchTypeParameter(parameterTypeArguments[i], declaredTypeArguments[i], typeParameter) is { } match)
                {
                    return match;
                }
            }
        }

        return null;
    }

    private static ITypeSymbol[]? InferTypesFromArgumentsAttribute(IMethodSymbol method, AttributeData argAttr, Compilation compilation)
    {
        if (argAttr.ConstructorArguments.Length == 0)
        {
            return null;
        }

        var inferredTypes = new Dictionary<string, ITypeSymbol>();
        var typeParameters = method.TypeParameters;

        if (!HasArgumentsArray(argAttr))
        {
            return null;
        }

        // Row values bind to the data parameters only; the engine supplies the CancellationToken.
        var methodParams = method.Parameters
            .Where(p => !p.Type.IsCancellationToken())
            .ToArray();

        // [Arguments(null)] passes a null array, which ArgumentsAttribute stores as one null value. Like any
        // other null element of the params object?[] argument, it infers object (as reflection mode does).
        if (IsNullArgumentsArray(argAttr))
        {
            if (typeParameters.Length == 1
                && methodParams.Length > 0
                && methodParams[0].Type is ITypeParameterSymbol nullTypeParam
                && SymbolEqualityComparer.Default.Equals(nullTypeParam, typeParameters[0]))
            {
                return [compilation.GetSpecialType(SpecialType.System_Object)];
            }

            return null;
        }

        var argumentValues = argAttr.ConstructorArguments[0].Values;

        // Method type parameters that received a null value, if any
        HashSet<string>? nullTypeParameters = null;

        // For each value in the params array
        for (var argIndex = 0; argIndex < argumentValues.Length && argIndex < methodParams.Length; argIndex++)
        {
            var methodParam = methodParams[argIndex];
            var argValue = argumentValues[argIndex];

            // Check if the method parameter type is a generic type parameter
            if (methodParam.Type is ITypeParameterSymbol typeParam)
            {
                // A null value (typed object) infers object only when no other value infers the type
                // parameter, so Run<T>(T first, T second) with [Arguments("a", null)] runs as Run<string>,
                // as with [Arguments(null, "a")] and in reflection mode
                if (argValue.IsNull)
                {
                    (nullTypeParameters ??= []).Add(typeParam.Name);

                    if (inferredTypes.ContainsKey(typeParam.Name))
                    {
                        continue;
                    }
                }

                // The argument value's type tells us what the generic type should be
                // For literal values, we need to infer the type from the value itself
                ITypeSymbol? argType = null;

                if (argValue.Type != null)
                {
                    argType = argValue.Type;
                }
                else if (argValue.Value != null)
                {
                    // For literal values, infer type from the value
                    var value = argValue.Value;

                    argType = value switch
                    {
                        int => compilation.GetSpecialType(SpecialType.System_Int32),
                        string => compilation.GetSpecialType(SpecialType.System_String),
                        bool => compilation.GetSpecialType(SpecialType.System_Boolean),
                        double => compilation.GetSpecialType(SpecialType.System_Double),
                        float => compilation.GetSpecialType(SpecialType.System_Single),
                        long => compilation.GetSpecialType(SpecialType.System_Int64),
                        char => compilation.GetSpecialType(SpecialType.System_Char),
                        byte => compilation.GetSpecialType(SpecialType.System_Byte),
                        decimal => compilation.GetSpecialType(SpecialType.System_Decimal),
                        _ => argType
                    };
                }

                if (argType != null)
                {
                    inferredTypes[typeParam.Name] = argType;
                }
            }
            // A lone array value for a trailing params T[] or plain T[] (e.g. [Arguments(new[] { 1, 2 })])
            // is the array itself, so T is its element type. Loose values are not used to infer T:
            // reflection mode cannot bind them yet (https://github.com/thomhurst/TUnit/issues/7099).
            else if (argIndex == methodParams.Length - 1
                     && argumentValues.Length == methodParams.Length
                     && methodParam.CollectsTrailingArguments()
                     && methodParam.Type is IArrayTypeSymbol { IsSZArray: true, ElementType: ITypeParameterSymbol elementTypeParam }
                     && !inferredTypes.ContainsKey(elementTypeParam.Name)
                     && argValue is { Kind: TypedConstantKind.Array, Type: IArrayTypeSymbol { ElementType: var elementType } })
            {
                inferredTypes[elementTypeParam.Name] = elementType;
            }
        }

        // A null value cannot be passed as a non-nullable value type, so a type parameter that received both
        // null and, say, 1 infers object: [Arguments(1, null)] runs as Run<object>(1, null), in either order
        // and in reflection mode, instead of Run<int> with the null turned into 0 (#7155)
        if (nullTypeParameters is not null)
        {
            foreach (var nullTypeParameter in nullTypeParameters)
            {
                if (inferredTypes.TryGetValue(nullTypeParameter, out var inferredType)
                    && inferredType.IsValueType
                    && inferredType.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
                {
                    inferredTypes[nullTypeParameter] = compilation.GetSpecialType(SpecialType.System_Object);
                }
            }
        }

        // Build the result array in the correct order
        if (inferredTypes.Count == typeParameters.Length)
        {
            var result = new ITypeSymbol[typeParameters.Length];
            for (var i = 0; i < typeParameters.Length; i++)
            {
                if (inferredTypes.TryGetValue(typeParameters[i].Name, out var type))
                {
                    result[i] = type;
                }
                else
                {
                    return null; // Missing type inference
                }
            }
            return result;
        }

        return null;
    }

    private static ITypeSymbol[]? InferTypesFromDataSourceAttribute(IMethodSymbol method, AttributeData dataSourceAttr)
    {
        var attrClass = dataSourceAttr.AttributeClass;
        if (attrClass == null)
        {
            return null;
        }

        // A generic method on a non-generic class uses the rules shared with analyzer TUnit0001.
        if (method.IsGenericMethod && !method.ContainingType.IsGenericType)
        {
            return TypedDataSourceInference.InferMethodTypeArguments(attrClass, method);
        }

        // Check if it's a typed data source by examining its base types
        var baseType = attrClass.BaseType;
        var hasGeneratorBase = false;
        while (baseType != null)
        {
            if (baseType.IsGenericType)
            {
                var baseTypeDef = baseType.OriginalDefinition;
                var baseTypeName = baseTypeDef.Name;
                var baseTypeNamespace = baseTypeDef.ContainingNamespace?.ToDisplayString();

                // A generic method takes its type arguments from an [Arguments<T>] row by matching the row
                // type against its parameters, as on a non-generic class (#7214). The class type arguments
                // come from the class's own sources.
                if (!hasGeneratorBase && method.IsGenericMethod && TypedDataSourceInference.IsTypedRowBase(baseType))
                {
                    return TypedDataSourceInference.InferMethodTypeArgumentsFromRowType(method, baseType.TypeArguments[0]);
                }

                // Check for typed data source base classes more precisely
                if (baseTypeName is "DataSourceGeneratorAttribute" or "AsyncDataSourceGeneratorAttribute" &&
                    baseTypeNamespace?.Contains("TUnit.Core") == true)
                {
                    hasGeneratorBase = true;

                    // Get the type arguments from the base class
                    var typeArgs = baseType.TypeArguments;

                    // For generic class inference (non-generic method)
                    if (!method.IsGenericMethod && method.ContainingType.IsGenericType)
                    {
                        var classTypeParams = method.ContainingType.TypeParameters;

                        // Single type parameter class
                        if (classTypeParams.Length == 1 && typeArgs.Length >= 1)
                        {
                            return new[] { typeArgs[0] };
                        }

                        // Multiple type parameters - check for tuple
                        if (typeArgs is
                            [
                                INamedTypeSymbol { IsTupleType: true } tupleType
                            ])
                        {
                            if (tupleType.TupleElements.Length == classTypeParams.Length)
                            {
                                return tupleType.TupleElements.Select(e => e.Type).ToArray();
                            }
                        }

                        // Direct match for multiple type args
                        if (typeArgs.Length == classTypeParams.Length)
                        {
                            return typeArgs.ToArray();
                        }
                    }
                    // For combined generic class and method
                    else if (method.IsGenericMethod && method.ContainingType.IsGenericType)
                    {
                        var totalGenericParams = method.TypeParameters.Length + method.ContainingType.TypeParameters.Length;

                        // Check if the data source provides types for all parameters
                        if (typeArgs is
                            [
                                INamedTypeSymbol { IsTupleType: true } tupleType
                            ])
                        {
                            if (tupleType.TupleElements.Length == totalGenericParams)
                            {
                                return tupleType.TupleElements.Select(e => e.Type).ToArray();
                            }
                        }

                        // Direct match for multiple type args
                        if (typeArgs.Length == totalGenericParams)
                        {
                            return typeArgs.ToArray();
                        }

                        // Otherwise the method type arguments alone, as on a non-generic class (#7164).
                        // Reflection mode's InferTypesFromTypedDataSource applies the same rules.
                        return TypedDataSourceInference.InferMethodTypeArguments(method, typeArgs);
                    }
                }
            }
            baseType = baseType.BaseType;
        }

        return null;
    }

    private static bool HasExplicitGenericTestTypes(TestMethodMetadata testMethod) =>
        testMethod.MethodAttributes.Any(static attribute =>
            attribute.AttributeClass?.IsOrInherits("global::TUnit.Core.GenerateGenericTestAttribute") is true);

    /// <summary>
    /// Infers a generic test method's type arguments from a [MethodDataSource] member's declared row type. Returns
    /// null when the row type does not determine them, or when one of them is a type the generated code cannot name,
    /// such as a private nested row class read through a private property: closing the method over it would not
    /// compile. <see cref="AddUninferredTypeArgumentFailures"/> then reports the rows as failed tests.
    /// </summary>
    private static ITypeSymbol[]? InferTypesFromMethodDataSource(TestMethodMetadata testMethod, AttributeData mdsAttr, ITypeSymbol[]? classTypes = null)
    {
        // Reflection mode runs instance and custom derived sources on explicit method types,
        // without adding declared-row instantiations. Preserve that discovery behavior.
        if (!DataSourceAttributeHelper.IsBuiltIn(mdsAttr.AttributeClass, "MethodDataSourceAttribute")
            && HasExplicitGenericTestTypes(testMethod))
        {
            return null;
        }

        var inferredTypes = InferTypesFromMethodDataSourceRowType(testMethod, mdsAttr, classTypes);
        return inferredTypes != null && FindInaccessibleType(inferredTypes, testMethod.CompilationContext.Compilation) == null
            ? inferredTypes
            : null;
    }

    /// <summary>
    /// The first of <paramref name="types"/> that generated code in the test assembly cannot name, or null.
    /// Accessibility of a constructed or array type includes its type arguments and element type.
    /// </summary>
    private static ITypeSymbol? FindInaccessibleType(ITypeSymbol[] types, Compilation compilation)
    {
        foreach (var type in types)
        {
            if (type is not ITypeParameterSymbol && !compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
            {
                return type;
            }
        }

        return null;
    }

    /// <summary>
    /// The class-level [MethodDataSource] attributes of a generic test class that name a member of the class itself
    /// (no class given) and whose rows belong on the instantiation with <paramref name="classTypeArgs"/>: those whose
    /// declared rows infer no types, because they name the class's type parameters (<c>IEnumerable&lt;T&gt;</c>) or
    /// their types are only known at run time (<c>object</c>, <c>object[]</c>, a non-generic <c>IEnumerable</c>, or a
    /// tuple such as <c>(object, string)</c> whose generic constructor column is <c>object</c>),
    /// so only the class's [GenerateGenericTest] types can close the class those members are read on; and those whose
    /// declared rows infer exactly these types through the constructor (<c>IEnumerable&lt;int&gt;</c> on
    /// <c>C&lt;T&gt;(T value)</c> for <c>C&lt;int&gt;</c>). Reflection mode groups both the same way (#7208).
    /// With <paramref name="includeUninferred"/> false, only the members whose declared rows infer these types.
    /// </summary>
    private static IEnumerable<AttributeData> GetOwnClassMethodDataSourcesForInstantiation(TestMethodMetadata testMethod, ITypeSymbol[] classTypeArgs, bool includeUninferred = true)
    {
        var compilation = testMethod.CompilationContext.Compilation;
        foreach (var attribute in testMethod.TypeSymbol.GetAttributes())
        {
            // Custom constructors may remap arguments; this parser handles only the built-in layout.
            if ((!DataSourceAttributeHelper.IsBuiltIn(attribute.AttributeClass, "MethodDataSourceAttribute") || attribute.AttributeClass!.IsGenericType)
                || attribute.ConstructorArguments is not [{ Value: string memberName }])
            {
                continue;
            }

            var member = ResolveMethodDataSourceMember(testMethod.TypeSymbol, memberName, attribute, compilation);
            if (member == null)
            {
                continue;
            }

            // Like reflection mode, a member whose declared rows infer no types through the constructor belongs on
            // every [GenerateGenericTest] instantiation, whatever the row's shape: IEnumerable<T>, object[], or a
            // tuple whose generic constructor column is declared as object, such as (object, string). A row that
            // names T in one column can still infer it from another: (int, T) on C<T>(T first, T second) infers int.
            var row = GetDeclaredMethodDataSourceRow(member, testMethod.CompilationContext.MethodDataSourceRowTypes, compilation);
            var inferred = row is not { } declaredRow
                ? null
                : InferClassTypesFromOwnMemberRowType(testMethod.TypeSymbol, declaredRow, compilation);
            if (GenericClassInferencePolicy.IncludesRow(inferred is null ? null : inferred.SequenceEqual(classTypeArgs, SymbolEqualityComparer.Default), includeUninferred))
            {
                yield return attribute;
            }
        }
    }

    /// <summary>
    /// The logical element types of a value tuple or <see cref="System.Tuple"/> type, or null for any other type.
    /// Mirrors reflection mode's <c>GetTupleElementTypes</c>: a System.Tuple nests elements past the seventh in a
    /// <c>TRest</c> System.Tuple.
    /// </summary>
    private static ITypeSymbol[]? GetTupleElementTypes(ITypeSymbol type, int remainingTupleBases = 0)
    {
        if (type is not INamedTypeSymbol namedType)
        {
            return null;
        }

        if (namedType.IsTupleType)
        {
            return namedType.TupleElements.Select(element => element.Type).ToArray();
        }

        if (namedType is not { Name: "Tuple" or "ValueTuple", Arity: >= 1 and <= 8, ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } })
        {
            // Only argument injection follows inherited ITuple implementations. Bound the
            // search because a System.Tuple subclass can itself appear as its own TRest.
            if (remainingTupleBases > 0)
            {
                for (var parent = namedType.BaseType; parent is { SpecialType: SpecialType.None }; parent = parent.BaseType)
                    if (IsReferenceTuple(parent)) return GetTupleElementTypes(parent, remainingTupleBases - 1);
            }
            return null;
        }

        if (namedType.Arity < 8)
        {
            return namedType.TypeArguments.ToArray();
        }

        return GetTupleElementTypes(namedType.TypeArguments[7], remainingTupleBases) is { } rest
            ? namedType.TypeArguments.Take(7).Concat(rest).ToArray()
            : null;
    }

    private static bool MatchesOpenRowType(ITypeSymbol parameter, ITypeSymbol row, Compilation compilation,
        Dictionary<ITypeSymbol, ITypeSymbol> bindings, bool reconstructTupleElements, bool overwriteBindings = false, bool exact = false)
    {
        if (parameter is ITypeParameterSymbol)
        {
            // Structural tuple-element inference follows ProcessTypeForGenerics: a repeated type parameter keeps the
            // candidate the other converts to (#7481), otherwise the later occurrence wins. Interface/base candidates
            // deliberately use strict bindings.
            if (overwriteBindings)
            {
                var hasEarlier = bindings.TryGetValue(parameter, out var earlier) && !SymbolEqualityComparer.Default.Equals(earlier, row);
                if (BindWidening(bindings, parameter.ToDisplayString(), exact, hasEarlier,
                        () => new RoslynTypeModel(compilation).HasImplicitConversion(row, earlier!)))
                {
                    bindings[parameter] = row;
                }

                return true;
            }
            if (bindings.TryGetValue(parameter, out var bound))
                return SymbolEqualityComparer.Default.Equals(bound, row);
            bindings.Add(parameter, row);
            return true;
        }
        // A sole tuple parameter is reconstructed element by element at invocation.
        // Closed elements do not contribute to inference: their values may support runtime
        // conversions that their declared types cannot prove (for example object boxing int).
        // Whole rows and interface/base candidates retain exact closed-argument matching.
        // overwriteBindings marks structural element inference, not candidate validation.
        if (!CodeGenerationHelpers.ContainsTypeParameter(parameter))
        {
            return (reconstructTupleElements && overwriteBindings) || SymbolEqualityComparer.Default.Equals(parameter, row);
        }

        // Tuple reconstruction can lift a non-nullable value into an open nullable element,
        // just as ProcessTypeForGenerics and reflection TryInferTypeMapping do during inference.
        if (reconstructTupleElements
            && parameter is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableParameter
            && row.IsValueType
            && row is not INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T })
        {
            return MatchesOpenRowType(nullableParameter.TypeArguments[0], row, compilation, bindings, true, overwriteBindings, exact);
        }

        // A single tuple argument is reconstructed by the generated binder, including across
        // Tuple and ValueTuple families. Multi-parameter rows require an exact constructed shape,
        // matching TupleHelper.MatchesOpenTuple, since their binder uses whole-type assignability.
        if (reconstructTupleElements && GetTupleElementTypes(parameter) is { } parameterElements
            && GetTupleElementTypes(row) is { } rowElements && parameterElements.Length == rowElements.Length)
        {
            for (var i = 0; i < parameterElements.Length; i++)
            {
                // Sole tuple arguments are rebuilt with per-element conversions. Preserve
                // the existing last-element inference through structurally matching elements;
                // nested interface/base candidates still require consistent bindings.
                var parameterElement = parameterElements[i];
                var rowElement = rowElements[i];
                if (parameterElement is INamedTypeSymbol
                    { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableElement
                    && rowElement.IsValueType)
                {
                    parameterElement = nullableElement.TypeArguments[0];
                    if (rowElement is INamedTypeSymbol
                        { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableRowElement)
                        rowElement = nullableRowElement.TypeArguments[0];
                }
                if (parameterElement is ITypeParameterSymbol)
                {
                    if (!MatchesOpenRowType(parameterElement, rowElement, compilation, bindings, true, overwriteBindings, exact)) return false;
                    continue;
                }
                if (!MatchesOpenRowType(parameterElements[i], rowElements[i], compilation, bindings, true, overwriteBindings, exact)) return false;
            }
            return true;
        }

        if (parameter is IArrayTypeSymbol array
            && row is IArrayTypeSymbol rowArray && array.Rank == rowArray.Rank)
        {
            return MatchesOpenRowType(array.ElementType, rowArray.ElementType, compilation, bindings, reconstructTupleElements, overwriteBindings, exact: true);
        }

        if (parameter is INamedTypeSymbol { IsGenericType: true } named
            && row is INamedTypeSymbol { IsGenericType: true } rowNamed
            && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, rowNamed.OriginalDefinition))
        {
            var validateCandidate = reconstructTupleElements && !overwriteBindings;
            // Nested symbols expose only their own arguments; infer enclosing arguments too.
            if (named.ContainingType is { } containingType
                && rowNamed.ContainingType is { } rowContainingType
                && !MatchesOpenRowType(containingType, rowContainingType, compilation, bindings,
                    reconstructTupleElements, overwriteBindings, exact: true)) return false;
            for (var i = 0; i < named.TypeArguments.Length; i++)
            {
                // Infer the open arguments first. Closed arguments are checked on the completed
                // candidate below, where interface variance has its correct direction and scope.
                if (validateCandidate && !CodeGenerationHelpers.ContainsTypeParameter(named.TypeArguments[i])) continue;
                if (!MatchesOpenRowType(named.TypeArguments[i], rowNamed.TypeArguments[i], compilation, bindings, reconstructTupleElements, overwriteBindings, exact: true)) return false;
            }
            if (validateCandidate)
            {
                var typeParameters = bindings.Keys.Cast<ITypeParameterSymbol>().ToImmutableArray();
                var typeArguments = typeParameters.Select(typeParameter => bindings[typeParameter]).ToArray();
                var completedParameter = SubstituteTypeParameters(parameter, typeParameters, typeArguments, compilation);
                return SatisfiesTypeConstraint(row, completedParameter, compilation);
            }
            return true;
        }

        // The binder also supports converting a derived element to a generic base class.
        // Only reconstruction permits this conversion; whole multi-parameter rows stay invariant.
        if (reconstructTupleElements && parameter is INamedTypeSymbol { IsGenericType: true, TypeKind: TypeKind.Class } classParameter)
        {
            for (var baseType = row.BaseType; baseType is not null; baseType = baseType.BaseType)
            {
                if (!SymbolEqualityComparer.Default.Equals(classParameter.OriginalDefinition, baseType.OriginalDefinition)) continue;
                var candidateBindings = new Dictionary<ITypeSymbol, ITypeSymbol>(bindings, SymbolEqualityComparer.Default);
                if (!MatchesOpenRowType(parameter, baseType, compilation, candidateBindings, true)) continue;
                CommitCandidateBindings(bindings, candidateBindings, parameter);
                return true;
            }
        }

        // Reconstructed tuple elements may bind a concrete collection to an open interface.
        // Keep candidate bindings isolated so a rejected interface cannot affect another match.
        if (reconstructTupleElements && parameter is INamedTypeSymbol { IsGenericType: true, TypeKind: TypeKind.Interface } interfaceParameter)
        {
            Dictionary<ITypeSymbol, ITypeSymbol>? agreedBindings = null;
            foreach (var implementedInterface in row.AllInterfaces)
            {
                if (!SymbolEqualityComparer.Default.Equals(interfaceParameter.OriginalDefinition, implementedInterface.OriginalDefinition)) continue;
                var candidateBindings = new Dictionary<ITypeSymbol, ITypeSymbol>(bindings, SymbolEqualityComparer.Default);
                if (!MatchesOpenRowType(parameter, implementedInterface, compilation, candidateBindings, true)) continue;
                // Match reflection without depending on either API's interface ordering.
                if (agreedBindings is not null)
                {
                    if (agreedBindings.Count != candidateBindings.Count) return false;
                    foreach (var binding in candidateBindings)
                        if (!agreedBindings.TryGetValue(binding.Key, out var agreed)
                            || !SymbolEqualityComparer.Default.Equals(agreed, binding.Value)) return false;
                }
                agreedBindings = candidateBindings;
            }
            if (agreedBindings is not null)
            {
                CommitCandidateBindings(bindings, agreedBindings, parameter);
                return true;
            }
        }

        // An unmatched reconstructed element supplies no structural bindings. Its declared
        // interface/base type may hide a compatible runtime value; let the binder cast it.
        // Candidate validation remains strict because it never overwrites bindings.
        return reconstructTupleElements && overwriteBindings;
    }

    // Bindings a base-class or interface candidate inferred come from its invariant type arguments, so they are exact:
    // a later bare value must not widen them (#7883 review).
    // Every type parameter the candidate's parameter type mentions is exact, including bindings the candidate only
    // confirmed; bindings it inherited from other elements keep their kind.
    private static void CommitCandidateBindings(Dictionary<ITypeSymbol, ITypeSymbol> bindings, Dictionary<ITypeSymbol, ITypeSymbol> candidate, ITypeSymbol parameterType)
    {
        var exactKeys = ExactBindings.GetOrCreateValue(bindings);
        foreach (var binding in candidate)
        {
            if (binding.Key is ITypeParameterSymbol typeParameter && ContainsTypeParameter(parameterType, typeParameter))
            {
                exactKeys.Add(binding.Key.ToDisplayString());
            }

            bindings[binding.Key] = binding.Value;
        }
    }

    private static ITypeSymbol[]? InferTypesFromMethodDataSourceRowType(TestMethodMetadata testMethod, AttributeData mdsAttr, ITypeSymbol[]? classTypes = null)
    {
        if (!DataSourceAttributeHelper.CanReadMethodSourceArguments(mdsAttr)
            || mdsAttr.ConstructorArguments.Length == 0)
        {
            return null;
        }

        // [MethodDataSource("Rows")], [MethodDataSource(typeof(Provider), "Rows")] or [MethodDataSource<Provider>("Rows")]
        INamedTypeSymbol providerType;
        string methodName;
        if (mdsAttr.ConstructorArguments is [{ Value: INamedTypeSymbol typeArgument }, { Value: string typedMethodName }])
        {
            providerType = typeArgument;
            methodName = typedMethodName;
        }
        else if (mdsAttr.ConstructorArguments[0].Value is string attributeMethodName)
        {
            providerType = mdsAttr.AttributeClass is { IsGenericType: true, TypeArguments: [INamedTypeSymbol genericProvider] }
                ? genericProvider
                : testMethod.TypeSymbol;
            methodName = attributeMethodName;
        }
        else
        {
            return null;
        }

        var compilation = testMethod.CompilationContext.Compilation;
        var dataSourceMember = ResolveMethodDataSourceMember(providerType, methodName, mdsAttr, compilation);
        var rowType = dataSourceMember == null ? null : GetMethodDataSourceRowType(dataSourceMember, testMethod.CompilationContext.MethodDataSourceRowTypes, compilation);
        if (rowType == null)
        {
            return null;
        }

        // Row values bind to the data parameters only; the engine supplies the CancellationToken.
        var testMethodParams = GetDataParameters(testMethod.MethodSymbol);
        ITypeSymbol CloseClassType(ITypeSymbol type) => classTypes is null || classTypes.Length != testMethod.TypeSymbol.TypeParameters.Length ? type
            : SubstituteTypeParameters(type, testMethod.TypeSymbol.TypeParameters, classTypes, compilation);

        // Rows the row reader reshapes (#7597) go through the shared declared-row reading, as in reflection mode: when it infers every method type,
        // both modes agree by construction. The shapes it leaves open fall through to the matching below.
        if (GetDeclaredMethodDataSourceRow(dataSourceMember!, testMethod.CompilationContext.MethodDataSourceRowTypes, compilation) is { } declaredRow
            && DeclaredRowInference.IsReshapedByRowReader(new RoslynTypeModel(compilation), declaredRow))
        {
            var shape = DescribeDataParameters(testMethod.MethodSymbol);
            var closedShape = new ConstructorRowInference.Constructor<ITypeSymbol>(shape.ParameterTypes.Select(CloseClassType).ToArray(),
                shape.RequiredCount, shape.CollectsTrailingArguments, shape.IsPublic, shape.IsTestConstructor,
                shape.TrailingElementType is { } trailing ? CloseClassType(trailing) : null);
            var methodTypeParameters = testMethod.MethodSymbol.TypeParameters;
            var shared = DeclaredRowInference.Infer(new RoslynTypeModel(compilation), closedShape,
                new DeclaredRowInference.DeclaredRow<ITypeSymbol>(CloseClassType(declaredRow.Type), declaredRow.WrapperRemoved, declaredRow.SpreadsReferenceArray),
                methodTypeParameters, type => type.SpecialType == SpecialType.System_Object || ContainsMethodTypeParameter(type, methodTypeParameters));
            if (DeclaredRowInference.IsComplete(shared))
            {
                return shared!.Select(static t => t!).ToArray();
            }
        }

        rowType = CloseClassType(rowType);
        var genericParams = testMethod.MethodSymbol.TypeParameters;
        var genericParamMap = new Dictionary<string, ITypeSymbol>();

        Dictionary<ITypeSymbol, ITypeSymbol>? wholeTupleBindings = null;
        var receivesWholeTuple = testMethodParams.Length > 1
            && GetTupleElementTypes(CloseClassType(testMethodParams[0].Type)) is not null
            && testMethodParams.Skip(1).All(parameter => parameter.IsOptional || parameter.IsParams
                || SymbolEqualityComparer.Default.Equals(parameter, testMethodParams[^1]) && parameter.CollectsTrailingArguments())
            && MatchesOpenRowType(CloseClassType(testMethodParams[0].Type), rowType, compilation,
                wholeTupleBindings = new Dictionary<ITypeSymbol, ITypeSymbol>(SymbolEqualityComparer.Default), reconstructTupleElements: false);
        var receivesBareReferenceTuple = testMethodParams.Length == 1
            && testMethodParams[0].Type is ITypeParameterSymbol
            && rowType is INamedTypeSymbol { IsTupleType: false, IsValueType: false }
            && GetTupleElementTypes(rowType) is not null
            && testMethod.MethodAttributes.Any(static attribute => attribute.AttributeClass?.IsOrInherits("global::TUnit.Core.GenerateGenericTestAttribute") is true);

        if (receivesWholeTuple)
        {
            foreach (var binding in wholeTupleBindings!)
                if (binding.Key is ITypeParameterSymbol parameter && genericParams.Contains(parameter))
                    genericParamMap[parameter.Name] = binding.Value;
        }
        else if (testMethodParams.Length == 1
            && GetTupleElementTypes(CloseClassType(testMethodParams[0].Type)) is not null)
        {
            var bindings = new Dictionary<ITypeSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
            if (!MatchesOpenRowType(CloseClassType(testMethodParams[0].Type), rowType, compilation,
                    bindings, reconstructTupleElements: true, overwriteBindings: true)) return null;
            foreach (var binding in bindings)
            {
                if (binding.Key is ITypeParameterSymbol parameter && genericParams.Contains(parameter))
                    genericParamMap[parameter.Name] = binding.Value;
            }
        }
        else if (GetTupleElementTypes(rowType) is { } tupleElements
            && !receivesBareReferenceTuple
            && !(testMethodParams.Length == 1 && GetTupleElementTypes(testMethodParams[0].Type) is not null))
        {
            // A tuple row is spread across the test method's parameters
            for (var i = 0; i < testMethodParams.Length && i < tupleElements.Length; i++)
            {
                ProcessTypeForGenerics(CloseClassType(testMethodParams[i].Type), tupleElements[i], genericParams, genericParamMap, testMethod.CompilationContext.Compilation);
            }
        }
        else if (testMethodParams.Length > 0)
        {
            // Any other row is a single value for the first parameter. This includes typed arrays
            // such as int[]: only object[] rows are spread (DataSourceHelpers.ToObjectArray).
            ProcessTypeForGenerics(CloseClassType(testMethodParams[0].Type), rowType, genericParams, genericParamMap, testMethod.CompilationContext.Compilation);
        }

        // Build the result array in the correct order
        var inferredTypes = new ITypeSymbol[genericParams.Length];
        for (var i = 0; i < genericParams.Length; i++)
        {
            if (!genericParamMap.TryGetValue(genericParams[i].Name, out var inferredType))
            {
                return null;
            }
            inferredTypes[i] = inferredType;
        }

        return inferredTypes;
    }

    /// <summary>
    /// Builds the argument list for calling a [MethodDataSource] method with its <c>Arguments</c>, which the
    /// generated factory holds in an <c>object[]</c> named <c>arguments</c>. It accepts what
    /// <see cref="ScoreDataSourceOverload"/> accepts, as reflection mode's binder and <c>BuildInvokeArgs</c> do:
    /// <list type="bullet">
    /// <item>A value that needs a numeric or nullable conversion, such as an <c>int</c> passed to a <c>long</c>
    /// parameter, is unboxed as its own type first. Casting the boxed value straight to the parameter type
    /// would throw <see cref="InvalidCastException"/>.</item>
    /// <item>A missing optional parameter is left out so its default applies, and a missing
    /// <c>CancellationToken</c> gets <c>CancellationToken.None</c>. Later parameters are passed by name.</item>
    /// </list>
    /// A missing required parameter is only reached when no overload accepts the <c>Arguments</c>
    /// (<see cref="ScoreDataSourceOverload"/> rejects such overloads, and TUnit0001 reports the mismatch at
    /// compile time). The generated call then throws a descriptive <see cref="InvalidOperationException"/>
    /// when the data source runs, instead of an <see cref="IndexOutOfRangeException"/>.
    /// A required parameter can follow a skipped optional one only in that same case: C# requires every
    /// parameter after an optional one to be optional or <c>params</c>, so a parameter after a skipped one
    /// is itself missing.
    /// When <paramref name="boundMethod"/> is set, <paramref name="method"/> is an override that the call binds to
    /// through that base declaration. C# would then fill in the base's defaults, so the override's defaults are
    /// passed explicitly, as reflection mode's <c>BuildInvokeArgs</c> reads them from the override. A default that
    /// has no C# expression is still left out, named after the base declaration's parameter.
    /// </summary>
    private static string BuildDataSourceCallArguments(IMethodSymbol method, TypedConstant arguments, Compilation compilation, IMethodSymbol? boundMethod = null)
    {
        var values = arguments is { Kind: TypedConstantKind.Array, IsNull: false }
            ? arguments.Values
            : ImmutableArray<TypedConstant>.Empty;

        var callArguments = new List<string>(method.Parameters.Length);
        var useNames = false;
        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var parameter = method.Parameters[i];
            var parameterType = parameter.Type.GloballyQualified();
            string value;

            if (i < values.Length)
            {
                var argumentType = values[i] is { IsNull: false, Type: { } type } ? type : null;
                var conversion = argumentType == null || SymbolEqualityComparer.Default.Equals(argumentType, parameter.Type)
                    ? default
                    : compilation.ClassifyCommonConversion(argumentType, parameter.Type);

                value = IsInvokeConversion(conversion, argumentType, parameter.Type) && (conversion.IsNumeric || conversion.IsNullable)
                    ? $"(({parameterType})({argumentType!.GloballyQualified()})arguments[{i.ToString(CultureInfo.InvariantCulture)}])"
                    : $"(({parameterType})arguments[{i.ToString(CultureInfo.InvariantCulture)}])";
            }
            else if (boundMethod != null && TupleArgumentHelper.TryFormatDefaultValue(parameter, out var defaultValue))
            {
                value = defaultValue;
            }
            else if (parameter.HasExplicitDefaultValue)
            {
                useNames = true;
                continue;
            }
            else if (parameter.Type.IsCancellationToken())
            {
                value = "global::System.Threading.CancellationToken.None";
            }
            else
            {
                var message = $"[MethodDataSource] {method.ContainingType.Name}.{method.Name} needs a value for parameter '{parameter.Name}', "
                    + $"but its Arguments supply {values.Length.ToString(CultureInfo.InvariantCulture)}. "
                    + "Pass a value for every required parameter of the data method.";
                value = $"(({parameterType})(arguments.Length > {i.ToString(CultureInfo.InvariantCulture)} ? arguments[{i.ToString(CultureInfo.InvariantCulture)}] "
                    + $": throw new global::System.InvalidOperationException({SymbolDisplay.FormatLiteral(message, quote: true)})))";
            }

            var parameterName = boundMethod?.Parameters[i].Name ?? parameter.Name;
            callArguments.Add(useNames ? $"@{parameterName}: {value}" : value);
        }

        return string.Join(", ", callArguments);
    }

    /// <summary>
    /// Picks the member a [MethodDataSource] reads, mirroring reflection mode's
    /// <c>MethodDataSourceAttribute.ResolveDataSourceMethod</c>: like <c>GetMethods</c> with
    /// <c>FlattenHierarchy</c>, the methods of the target type and of every base type are candidates, except
    /// private base members and base methods that a more derived type overrides or hides by signature.
    /// The overload that accepts the attribute's <c>Arguments</c> wins (exact argument types over implicit
    /// conversions); on an exact tie the most derived declaration wins, as with the reflection binder. When no
    /// method applies, a property or field of the first type that declares the name is used. Both the
    /// generated factory and generic type inference use this, so the closed test method always matches the
    /// rows the factory produces. The factory calls a method through its declaring type, because C# overload
    /// resolution on the target type would discard a base overload once a derived one is applicable
    /// (https://github.com/thomhurst/TUnit/issues/7202).
    /// </summary>
    internal static ISymbol? ResolveMethodDataSourceMember(ITypeSymbol targetType, string memberName, AttributeData attr, Compilation compilation, bool runtimeProperty = false)
    {
        var argumentsProperty = attr.NamedArguments.FirstOrDefault(x => x.Key == "Arguments");
        var arguments = argumentsProperty is { Key: not null, Value: { IsNull: false, Kind: TypedConstantKind.Array } }
            ? argumentsProperty.Value.Values
            : ImmutableArray<TypedConstant>.Empty;

        ImmutableArray<ISymbol> firstDeclaredMembers = default;
        ISymbol? inheritedValue = null;
        IMethodSymbol? bestMethod = null;
        IMethodSymbol? firstMethod = null;
        var bestScore = -1;
        List<IMethodSymbol>? candidates = null;

        // Walk base types: with [InheritsTests] (or a data member declared on a base class) the member
        // may not be declared directly on the test class. Missing it would emit a plain
        // MethodDataSourceAttribute without a Factory (https://github.com/thomhurst/TUnit/issues/6162).
        for (var searchType = targetType; searchType is not null; searchType = searchType.BaseType)
        {
            var members = searchType.GetMembers(memberName);
            if (members.Length == 0)
            {
                continue;
            }

            var isFirstDeclaringType = firstDeclaredMembers.IsDefault;
            if (isFirstDeclaringType)
            {
                firstDeclaredMembers = members;
            }

            var isBaseType = !SymbolEqualityComparer.Default.Equals(searchType, targetType);
            foreach (var member in members)
            {
                if (member is not IMethodSymbol method)
                {
                    // ResolveInheritedProvider falls back to the nearest readable property
                    // or field when no method accepts the supplied arguments.
                    if (runtimeProperty && inheritedValue == null && (!isBaseType || member.DeclaredAccessibility != Accessibility.Private)
                        && member is IFieldSymbol or IPropertySymbol { IsIndexer: false, GetMethod: not null })
                        inheritedValue = member;
                    continue;
                }

                // Reflection never returns a private base member, nor a base method that a derived one overrides
                // or hides by signature. Only generated calls need an accessible member.
                // Injected properties resolve their provider through reflection at runtime.
                if (isBaseType
                    && (method.DeclaredAccessibility == Accessibility.Private
                        || !runtimeProperty && !compilation.IsSymbolAccessibleWithin(method, compilation.Assembly)
                        || IsHiddenBySignature(method, candidates)))
                {
                    continue;
                }

                (candidates ??= []).Add(method);

                // A generic data method is never a fallback while a non-generic one exists: its type arguments
                // cannot be inferred from the Arguments, and inference would close the test over its open T
                if (isFirstDeclaringType && (firstMethod == null || (firstMethod.IsGenericMethod && !method.IsGenericMethod)))
                {
                    firstMethod = method;
                }

                // Strictly better only, so on an exact tie the earlier, more derived declaration is kept, as the
                // reflection binder prefers the most derived of otherwise equal methods
                var score = ScoreDataSourceOverload(method, arguments, compilation);
                if (score > bestScore
                    || (score == bestScore && score >= 0 && IsMoreSpecificDataSourceOverload(method, bestMethod!, arguments.Length, compilation)))
                {
                    // On a tie, the overload with the more specific parameter types wins, as with the reflection
                    // binder: Rows(long) beats Rows(object) for an int argument.
                    bestScore = score;
                    bestMethod = method;
                }
            }
        }

        if (bestMethod != null)
        {
            return bestMethod;
        }

        if (runtimeProperty) return inheritedValue;
        if (firstDeclaredMembers.IsDefault)
        {
            return null;
        }

        // No overload accepts the arguments: prefer a property or field, else keep the first
        // method so the generated call reports the mismatch as before. Generic type inference may then
        // read the row type of a method whose call fails. That is harmless: TUnit0001 reports Arguments
        // that no overload accepts as a compile error, so this is reached only with it suppressed, and the
        // data source then fails when it runs, as it does in reflection mode. Returning null instead would
        // leave a generic test with no inferred type arguments, so it would disappear without an error.
        foreach (var member in firstDeclaredMembers)
        {
            if (member is IPropertySymbol or IFieldSymbol)
            {
                return member;
            }
        }

        return firstMethod ?? firstDeclaredMembers[0];
    }

    /// <summary>
    /// Whether a more derived candidate already declares <paramref name="method"/>'s signature (same type
    /// parameter count, parameter types and ref kinds), so it overrides or hides this base method and
    /// reflection's <c>GetMethods</c> would not return it.
    /// </summary>
    private static bool IsHiddenBySignature(IMethodSymbol method, List<IMethodSymbol>? derivedCandidates)
    {
        if (derivedCandidates is null)
        {
            return false;
        }

        foreach (var derived in derivedCandidates)
        {
            if (derived.Arity != method.Arity || derived.Parameters.Length != method.Parameters.Length)
            {
                continue;
            }

            var sameSignature = true;
            for (var i = 0; i < method.Parameters.Length; i++)
            {
                if (derived.Parameters[i].RefKind != method.Parameters[i].RefKind
                    || !SymbolEqualityComparer.Default.Equals(derived.Parameters[i].Type, method.Parameters[i].Type))
                {
                    sameSignature = false;
                    break;
                }
            }

            if (sameSignature)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether every parameter of <paramref name="candidate"/> that receives an argument converts implicitly to the
    /// matching parameter of <paramref name="other"/>, and they differ. Mirrors <c>IsMoreSpecific</c> in
    /// <c>MethodDataSourceAttribute</c>.
    /// </summary>
    private static bool IsMoreSpecificDataSourceOverload(IMethodSymbol candidate, IMethodSymbol other, int argumentCount, Compilation compilation)
    {
        // Only called for two overloads that both scored >= 0, and ScoreDataSourceOverload returns -1 when
        // there are more arguments than parameters, so both have at least argumentCount parameters. Check it anyway:
        // an exception here would surface as an opaque generator failure, and "not more specific" is a safe answer.
        if (argumentCount > candidate.Parameters.Length || argumentCount > other.Parameters.Length)
        {
            return false;
        }

        var anyDifferent = false;
        for (var i = 0; i < argumentCount; i++)
        {
            var candidateType = candidate.Parameters[i].Type;
            var otherType = other.Parameters[i].Type;
            if (SymbolEqualityComparer.Default.Equals(candidateType, otherType))
            {
                continue;
            }

            if (compilation.ClassifyCommonConversion(candidateType, otherType) is not { IsImplicit: true, IsUserDefined: false })
            {
                return false;
            }

            anyDifferent = true;
        }

        return anyDifferent;
    }

    /// <summary>
    /// Scores how well <paramref name="method"/> accepts the [MethodDataSource] <c>Arguments</c>:
    /// -1 when it cannot be called with them, otherwise higher for exact argument types.
    /// An overload with exactly one parameter per argument always outranks one that needs missing
    /// parameters filled in, because reflection mode's binder only considers exact-count overloads.
    /// It falls back to the method's name alone, which works when there is a single overload.
    /// Missing trailing parameters must be optional or a CancellationToken, which is what reflection
    /// mode's <c>BuildInvokeArgs</c> fills in and <see cref="BuildDataSourceCallArguments"/> emits.
    /// </summary>
    private static int ScoreDataSourceOverload(IMethodSymbol method, ImmutableArray<TypedConstant> arguments, Compilation compilation)
    {
        var parameters = method.Parameters;

        // A generic data method needs type arguments the Arguments cannot supply. Reflection mode's binder skips it
        // too, so IEnumerable<int> Rows() wins over IEnumerable<T> Rows<T>() whichever is declared first.
        if (method.IsGenericMethod || arguments.Length > parameters.Length)
        {
            return -1;
        }

        // Each argument adds at most 2, so this base puts every exact-count overload above every other one
        var score = arguments.Length == parameters.Length ? 2 * arguments.Length + 1 : 0;
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameterType = parameters[i].Type;
            if (i >= arguments.Length)
            {
                if (!parameters[i].HasExplicitDefaultValue && !parameterType.IsCancellationToken())
                {
                    return -1;
                }

                continue;
            }

            var argument = arguments[i];
            if (argument.IsNull || argument.Type == null)
            {
                if (parameterType.IsValueType && parameterType.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
                {
                    return -1;
                }

                continue;
            }

            if (SymbolEqualityComparer.Default.Equals(argument.Type, parameterType))
            {
                score += 2;
            }
            else if (IsInvokeConversion(compilation.ClassifyCommonConversion(argument.Type, parameterType), argument.Type, parameterType))
            {
                score += 1;
            }
            else
            {
                return -1;
            }
        }

        return score;
    }

    /// <summary>
    /// Whether <paramref name="conversion"/> from a boxed <paramref name="argumentType"/> argument to
    /// <paramref name="parameterType"/> is one that reflection mode's binder and <c>MethodInfo.Invoke</c> also make:
    /// implicit reference and boxing conversions, built-in numeric widening other than to <c>decimal</c>, and
    /// <c>T</c> to <c>Nullable&lt;T&gt;</c>. C# also converts <c>int</c> to <c>decimal</c> or <c>long?</c>, but
    /// reflection cannot, so accepting them would make the two modes call different overloads: for <c>1</c>,
    /// <c>Rows(object)</c> in reflection mode and <c>Rows(decimal)</c> here. User-defined operators never apply.
    /// Mirrors <c>ScoreArguments</c> in <c>MethodDataSourceAttribute</c>.
    /// </summary>
    private static bool IsInvokeConversion(Microsoft.CodeAnalysis.Operations.CommonConversion conversion, ITypeSymbol? argumentType, ITypeSymbol parameterType)
    {
        if (conversion is not { IsImplicit: true, IsUserDefined: false })
        {
            return false;
        }

        if (conversion.IsNullable)
        {
            return parameterType is INamedTypeSymbol { TypeArguments: [var underlying] }
                && SymbolEqualityComparer.Default.Equals(underlying, argumentType);
        }

        return !conversion.IsNumeric || parameterType.SpecialType != SpecialType.System_Decimal;
    }

    /// <summary>
    /// Returns the declared type of one data row produced by a [MethodDataSource] member, unwrapping the
    /// shapes the generated factory enumerates: <c>Task&lt;T&gt;</c>/<c>ValueTask&lt;T&gt;</c>, then
    /// <c>IEnumerable&lt;T&gt;</c> or arrays (or <c>IAsyncEnumerable&lt;T&gt;</c> when not task-wrapped),
    /// then one <c>Func&lt;T&gt;</c>, one <c>TestDataRow&lt;T&gt;</c> and one <c>Func&lt;T&gt;</c> inside it,
    /// matching what the runtime row reader invokes and unwraps.
    /// Returns <see langword="null"/> when the row type cannot say anything about the test's type
    /// arguments (<c>object</c> or <c>object[]</c> rows, or a non-generic <c>IEnumerable</c>), since
    /// those are only known at runtime.
    /// </summary>
    private static ITypeSymbol? GetMethodDataSourceRowType(ISymbol dataSourceMember, MethodDataSourceRowTypes wellKnown, Compilation compilation)
        => GetMethodDataSourceRowType(dataSourceMember, wellKnown, compilation, normalizeReferenceArray: false, out _, out _);

    /// <summary>
    /// The declared row as the shared <see cref="DeclaredRowInference"/> reads it: the row type, whether a TestDataRow
    /// wrapper was removed, and whether that wrapper holds a reference array that UnwrapArray spreads into its elements
    /// (the row type is then the element type). Mirrors reflection's <c>MethodDataSourceAttribute.GetDeclaredRowType</c>.
    /// </summary>
    private static DeclaredRowInference.DeclaredRow<ITypeSymbol>? GetDeclaredMethodDataSourceRow(ISymbol dataSourceMember, MethodDataSourceRowTypes wellKnown, Compilation compilation)
        => GetMethodDataSourceRowType(dataSourceMember, wellKnown, compilation, normalizeReferenceArray: true, out var wrapperRemoved, out var spreads) is { } rowType
            ? new DeclaredRowInference.DeclaredRow<ITypeSymbol>(rowType, wrapperRemoved, spreads)
            : null;

    private static ITypeSymbol? GetMethodDataSourceRowType(ISymbol dataSourceMember, MethodDataSourceRowTypes wellKnown, Compilation compilation,
        bool normalizeReferenceArray, out bool wrapperRemoved, out bool spreadsReferenceArray, ITypeSymbol? injectedPropertyType = null)
    {
        wrapperRemoved = false;
        spreadsReferenceArray = false;
        var type = dataSourceMember switch
        {
            IMethodSymbol method => method.ReturnType,
            IPropertySymbol property => property.Type,
            IFieldSymbol field => field.Type,
            _ => null
        };

        if (type == null)
        {
            return null;
        }

        // Looked up once per compilation, not per attribute
        var taskType = wellKnown.TaskType;
        var valueTaskType = wellKnown.ValueTaskType;
        var funcType = wellKnown.FuncType;
        var asyncEnumerableType = wellKnown.AsyncEnumerableType;
        var testDataRowType = wellKnown.TestDataRowType;

        var isTaskWrapped = false;
        if (type is INamedTypeSymbol { IsGenericType: true } namedTask
            && (IsDefinition(namedTask, taskType) || IsDefinition(namedTask, valueTaskType)))
        {
            type = namedTask.TypeArguments[0];
            isTaskWrapped = true;
        }

        if (type is IArrayTypeSymbol arrayType)
        {
            type = arrayType.ElementType;
        }
        else if (type.SpecialType != SpecialType.System_String && !type.IsTupleType)
        {
            // The Task/ValueTask factories only enumerate a synchronous IEnumerable; an awaited
            // IAsyncEnumerable is passed through as one row, as in reflection mode.
            if (!isTaskWrapped && GetGenericInterfaceArgument(type, asyncEnumerableType) is { } asyncElementType)
            {
                type = asyncElementType;
            }
            else if (type.IsIEnumerable(compilation, out var elementType))
            {
                type = elementType;
            }
            else if (IsNonGenericEnumerable(type))
            {
                // A non-generic IEnumerable is enumerated by the factory, but its items' types are unknown
                return null;
            }
        }

        if (injectedPropertyType != null)
            return GetPropertySourceValue(type, injectedPropertyType, wellKnown, methodSource: true);

        // Peel only the layers the row reader removes: DataSourceHelpers.ToObjectArray invokes one
        // outer Func, then TestDataRowUnwrapper.UnwrapArray strips one TestDataRow and invokes one
        // Func inside it. Anything nested deeper reaches the test as a value (e.g. a Func<int> row
        // from Func<Func<int>>), so inference must see that value's type too.
        type = Unwrap(type, funcType);
        // Runtime unwrapping uses ITestDataRow, including records derived from TestDataRow<T>.
        for (var candidate = type as INamedTypeSymbol; candidate is not null; candidate = candidate.BaseType)
        {
            if (TryUnwrap(candidate, testDataRowType, out var rowData))
            {
                type = Unwrap(rowData, funcType);
                wrapperRemoved = true;
                // UnwrapArray spreads an object?[] payload, which a reference array is through covariance.
                if (normalizeReferenceArray && type is IArrayTypeSymbol { IsSZArray: true, ElementType: { IsReferenceType: true } and not ITypeParameterSymbol } referenceArray)
                {
                    type = referenceArray.ElementType;
                    spreadsReferenceArray = true;
                }

                break;
            }
        }

        if (type.SpecialType == SpecialType.System_Object
            || !spreadsReferenceArray && type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Object })
        {
            return null;
        }

        return type;

        static bool IsDefinition(INamedTypeSymbol type, INamedTypeSymbol? definition)
            => definition != null && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, definition);

        static ITypeSymbol Unwrap(ITypeSymbol type, INamedTypeSymbol? definition)
            => TryUnwrap(type, definition, out var inner) ? inner : type;

        static bool TryUnwrap(ITypeSymbol type, INamedTypeSymbol? definition, out ITypeSymbol inner)
        {
            if (type is INamedTypeSymbol { IsGenericType: true } wrapper && IsDefinition(wrapper, definition))
            {
                inner = wrapper.TypeArguments[0];
                return true;
            }

            inner = type;
            return false;
        }

        static bool IsNonGenericEnumerable(ITypeSymbol type)
        {
            if (type.SpecialType == SpecialType.System_Collections_IEnumerable)
            {
                return true;
            }

            foreach (var @interface in type.AllInterfaces)
            {
                if (@interface.SpecialType == SpecialType.System_Collections_IEnumerable)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private static ITypeSymbol? GetGenericInterfaceArgument(ITypeSymbol type, INamedTypeSymbol? interfaceDefinition)
    {
        if (interfaceDefinition == null)
        {
            return null;
        }

        if (type is INamedTypeSymbol { IsGenericType: true } namedType
            && SymbolEqualityComparer.Default.Equals(namedType.OriginalDefinition, interfaceDefinition))
        {
            return namedType.TypeArguments[0];
        }

        foreach (var @interface in type.AllInterfaces)
        {
            if (SymbolEqualityComparer.Default.Equals(@interface.OriginalDefinition, interfaceDefinition))
            {
                return @interface.TypeArguments[0];
            }
        }

        return null;
    }

    /// <summary>
    /// The class type arguments a method-level [MethodDataSource] on a non-generic test method of a generic class infers
    /// from its member's declared rows (#7224, #7597). The member is resolved as invocation resolves it: on the test
    /// class, on a <c>typeof(Provider)</c> or <c>[MethodDataSource&lt;Provider&gt;]</c>, by overload for its
    /// <c>Arguments</c>, and may be a method, property or field returning rows directly, through Task/ValueTask, as an
    /// array, IEnumerable or IAsyncEnumerable, with Func and TestDataRow wrappers. The rows are read against the test
    /// method's data parameters by the shared <see cref="DeclaredRowInference"/>, as reflection mode reads them.
    /// </summary>
    private static ITypeSymbol[]? InferClassTypesFromMethodDataSource(TestMethodMetadata testMethod, AttributeData mdsAttr)
    {
        // An instance source reads the closed class's instance, as in reflection mode it never infers the class.
        if (!DataSourceAttributeHelper.CanReadMethodSourceArguments(mdsAttr)
            || DataSourceAttributeHelper.IsOrInheritsBuiltIn(mdsAttr.AttributeClass, "InstanceMethodDataSourceAttribute")
            || GetMethodDataSourceProvider(testMethod.TypeSymbol, mdsAttr) is not var (providerType, methodName))
        {
            return null;
        }

        var testClass = testMethod.TypeSymbol;
        var compilation = testMethod.CompilationContext.Compilation;

        // Constructor data that supplies every class type takes precedence over nullable method rows.
        // Incomplete constructor arguments still need their class types inferred from the method.
        // Keep the source on that class instead of creating a second row-inferred class.
        if (GetDataParameters(testMethod.MethodSymbol).Any(p => ContainsNullableClassParameter(p.Type))
            && testClass.GetAttributesIncludingBaseTypes().Any(a =>
                a.AttributeClass is { } attributeClass && DataSourceAttributeHelper.IsDataSourceAttribute(attributeClass)
                && !(ClassRowSuppliesNoTypeArguments(testClass, a, compilation, includePartialRows: true))))
        {
            return null;
        }

        if (ResolveMethodDataSourceMember(providerType, methodName, mdsAttr, compilation) is not { } member
            || GetDeclaredMethodDataSourceRow(member, testMethod.CompilationContext.MethodDataSourceRowTypes, compilation) is not { } row)
        {
            return null;
        }

        var model = new RoslynTypeModel(compilation);
        var inferred = DeclaredRowInference.Infer(model, DescribeDataParameters(testMethod.MethodSymbol), row,
            testClass.TypeParameters, IsUnknownDeclaredType);
        if (!DeclaredRowInference.IsComplete(inferred))
        {
            return null;
        }

        // Generated code must be able to name the inferred types, as on the method-level path (FindInaccessibleType).
        var result = inferred!.Select(static t => t!).ToArray();
        return result.Any(CodeGenerationHelpers.ContainsTypeParameter) || FindInaccessibleType(result, compilation) is not null ? null : result;
    }

    /// <summary>
    /// The class types a method source other than [Arguments] and [MethodDataSource] infers of its own: through its
    /// typed generator base (ClassDataSource&lt;int&gt;), or through a parameter attribute implementing IInfersType&lt;T&gt;
    /// (Matrix&lt;int&gt;). Such a source runs only on the instantiation it infers. Mirrors reflection's
    /// <c>InferClassTypesFromTypedMethodSource</c> beside type-free class rows (#7390).
    /// </summary>
    private static ITypeSymbol[]? InferClassTypesOfOtherMethodSource(TestMethodMetadata testMethod, AttributeData source)
        => DataSourceAttributeHelper.IsArguments(source.AttributeClass)
           || DataSourceAttributeHelper.IsOrInheritsBuiltIn(source.AttributeClass, "MethodDataSourceAttribute")
            ? null
            : InferTypesFromDataSourceAttribute(testMethod.MethodSymbol, source) is { Length: > 0 } typed
                ? typed
                : InferTypesFromTypedDataSourceForClass(testMethod.TypeSymbol, testMethod.MethodSymbol) is { Length: > 0 } parameterTypes
                    ? parameterTypes
                    : null;

    /// <summary>
    /// Whether a class source's declared member rows close the class in the class phase: one declared on the class itself,
    /// or an inherited own-class member. An inherited typeof(Provider) source is partitioned by its rows' values instead, as
    /// reflection mode reads it (#7543). Used both to create those instantiations and to decide whether class sources supply
    /// compile-time types, so the two cannot disagree.
    /// </summary>
    private static bool IsClassPhaseMemberSource(TestMethodMetadata testMethod, AttributeData attribute)
        => testMethod.TypeSymbol.GetAttributes().Contains(attribute)
           || attribute.ConstructorArguments is [{ Kind: TypedConstantKind.Primitive, Value: string }];

    private static bool ContainsMethodTypeParameter(ITypeSymbol type, ImmutableArray<ITypeParameterSymbol> typeParameters) => type switch
    {
        ITypeParameterSymbol parameter => typeParameters.Contains(parameter, SymbolEqualityComparer.Default),
        IArrayTypeSymbol array => ContainsMethodTypeParameter(array.ElementType, typeParameters),
        INamedTypeSymbol named => named.TypeArguments.Any(argument => ContainsMethodTypeParameter(argument, typeParameters)),
        _ => false
    };

    /// <summary>
    /// The type a [MethodDataSource] reads its member from and the member's name: the test class, a
    /// <c>typeof(Provider)</c> argument, or the type argument of <c>[MethodDataSource&lt;Provider&gt;]</c>.
    /// </summary>
    private static (ITypeSymbol Provider, string Name)? GetMethodDataSourceProvider(INamedTypeSymbol typeSymbol, AttributeData mdsAttr)
    {
        if (mdsAttr.ConstructorArguments is [{ Value: INamedTypeSymbol typeArgument }, { Value: string typedMethodName }])
        {
            return (typeArgument, typedMethodName);
        }

        if (mdsAttr.ConstructorArguments is [{ Value: string methodName }, ..])
        {
            return (mdsAttr.AttributeClass is { IsGenericType: true, TypeArguments: [INamedTypeSymbol genericProvider] }
                ? genericProvider
                : typeSymbol, methodName);
        }

        return null;
    }

    // Match the recursive shapes visited by ProcessTypeForGenerics so constructor precedence also
    // applies to nullable class parameters nested in arrays, tuples and other generic types.
    private static bool ContainsNullableClassParameter(ITypeSymbol type) => type switch
    {
        INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T,
            TypeArguments: [var underlying] } => CodeGenerationHelpers.ContainsTypeParameter(underlying),
        IArrayTypeSymbol array => ContainsNullableClassParameter(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.Any(ContainsNullableClassParameter),
        _ => false
    };

    // Type parameters bound from an exact position (an array element or a type argument other than a tuple's) in a
    // binding table; such a binding is never widened by a bare value, as in the shared unifier (#7883 review).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, HashSet<string>> ExactBindings = new();

    private static bool BindWidening(object table, string key, bool exact, bool hasEarlier, Func<bool> laterConvertsToEarlier)
    {
        var exactKeys = ExactBindings.GetOrCreateValue(table);
        if (exact)
        {
            exactKeys.Add(key);
            return true;
        }

        // A repeated bare type parameter keeps the candidate the other converts to (#7481); an exact binding stays.
        return !(hasEarlier && (exactKeys.Contains(key) || laterConvertsToEarlier()));
    }

    private static void ProcessTypeForGenerics(ITypeSymbol paramType, ITypeSymbol actualType, ImmutableArray<ITypeParameterSymbol> genericParams, Dictionary<string, ITypeSymbol> genericParamMap, Compilation? compilation = null, bool exact = false)
    {
        // Direct type parameter match. Repeated bare occurrences widen to the type the others convert to; a binding
        // from an exact position wins. Reflection's MapGenericParameters applies the same rule.
        if (paramType is ITypeParameterSymbol typeParam && genericParams.Contains(typeParam))
        {
            var hasEarlier = genericParamMap.TryGetValue(typeParam.Name, out var existing)
                && !SymbolEqualityComparer.Default.Equals(existing, actualType);
            if (compilation is null
                || BindWidening(genericParamMap, typeParam.Name, exact, hasEarlier,
                    () => new RoslynTypeModel(compilation).HasImplicitConversion(actualType, existing!)))
            {
                genericParamMap[typeParam.Name] = actualType;
            }

            return;
        }

        // A non-nullable value row can bind to a nullable value type. Recurse through
        // constructed structs too, matching reflection discovery for shapes such as KeyValuePair<T, int>?.
        if (paramType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableParameter
            && actualType.IsValueType
            && actualType is not INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T })
        {
            ProcessTypeForGenerics(nullableParameter.TypeArguments[0], actualType, genericParams, genericParamMap, compilation, exact);
            return;
        }

        // Arrays such as T[] fed an int[]
        if (paramType is IArrayTypeSymbol paramArray
            && actualType is IArrayTypeSymbol actualArray
            && paramArray.Rank == actualArray.Rank)
        {
            ProcessTypeForGenerics(paramArray.ElementType, actualArray.ElementType, genericParams, genericParamMap, compilation, exact: true);
            return;
        }

        // Check for generic types like IEnumerable<T>, Func<T1, T2>, etc. A tuple's elements keep its bound kind.
        if (paramType is INamedTypeSymbol { IsGenericType: true } namedParamType &&
            actualType is INamedTypeSymbol { IsGenericType: true } namedActualType &&
            namedParamType.OriginalDefinition.Equals(namedActualType.OriginalDefinition, SymbolEqualityComparer.Default))
        {
            var elementExact = !namedParamType.IsTupleType && !IsReferenceTupleDefinition(namedParamType) || exact;
            for (var i = 0; i < namedParamType.TypeArguments.Length && i < namedActualType.TypeArguments.Length; i++)
            {
                ProcessTypeForGenerics(namedParamType.TypeArguments[i], namedActualType.TypeArguments[i], genericParams, genericParamMap, compilation, elementExact);
            }
        }
    }

    private static bool IsReferenceTupleDefinition(INamedTypeSymbol type)
        => type is { Name: "Tuple", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } };

    /// <summary>
    /// Validates the method's own type arguments. Class type parameters are validated separately by
    /// <see cref="ValidateClassTypeConstraints"/>, but a method constraint may name them
    /// (<c>where U : IEnumerable&lt;T&gt;</c>), so the class's type arguments, when known, are
    /// substituted into the method's constraints before they are checked.
    /// </summary>
    private static bool ValidateTypeConstraints(IMethodSymbol method, ITypeSymbol[] typeArguments, Compilation compilation,
        INamedTypeSymbol? classSymbol = null, ITypeSymbol[]? classTypeArguments = null)
    {
        var methodTypeParams = method.TypeParameters;

        return methodTypeParams.Length == typeArguments.Length
            && !TryFindConstraintViolation(methodTypeParams, typeArguments, compilation, out _, classSymbol, classTypeArguments);
    }

    /// <summary>
    /// Describes the first method generic constraint that <paramref name="typeArguments"/> breaks.
    /// The wording matches <c>TestGenericTypeResolver.ValidateAgainstConstraints</c> in TUnit.Engine,
    /// so source-generated and reflection modes report the same failure message.
    /// </summary>
    private static string DescribeMethodConstraintViolation(IMethodSymbol method, ITypeSymbol[] typeArguments, Compilation compilation,
        INamedTypeSymbol? classSymbol = null, ITypeSymbol[]? classTypeArguments = null)
        => DescribeConstraintViolation(method.TypeParameters, typeArguments, $"method '{method.Name}'", compilation, classSymbol, classTypeArguments);

    /// <summary>
    /// A key that identifies one attribute application, so that each invalid row or type is
    /// reported once even when it is visited by several inference passes.
    /// </summary>
    private static string GetAttributeKey(AttributeData attribute)
    {
        return attribute.ApplicationSyntaxReference is { } reference
            ? $"{reference.SyntaxTree.FilePath}:{reference.Span.Start.ToString(CultureInfo.InvariantCulture)}"
            : RuntimeHelpers.GetHashCode(attribute).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Describes the first generic constraint of <paramref name="typeParams"/> that
    /// <paramref name="typeArguments"/> break. The wording matches <c>TestGenericTypeResolver</c> and
    /// <c>ReflectionGenericTypeResolver.FindConstraintViolation</c> in TUnit.Engine, so
    /// source-generated and reflection modes report the same failure message.
    /// </summary>
    private static string DescribeConstraintViolation(ImmutableArray<ITypeParameterSymbol> typeParams, ITypeSymbol[] typeArguments, string owner, Compilation compilation,
        INamedTypeSymbol? outerType = null, ITypeSymbol[]? outerTypeArguments = null)
    {
        if (TryFindConstraintViolation(typeParams, typeArguments, compilation, out var message, outerType, outerTypeArguments) && message != null)
        {
            return message;
        }

        // A constraint without a specific message (such as new()): reflection mode reports the
        // MakeGenericType/MakeGenericMethod failure with this wording.
        var typeArgumentNames = string.Join(", ", typeArguments.Select(GetRuntimeTypeName));
        return $"Type arguments '{typeArgumentNames}' do not satisfy the generic constraints of {owner}";
    }

    /// <summary>
    /// The name that <c>System.Type.Name</c> gives <paramref name="type"/>, so constraint messages read the
    /// same in both modes. Roslyn gives arrays an empty <c>MetadataName</c>; reflection names them <c>Int32[]</c>.
    /// </summary>
    private static string GetRuntimeTypeName(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => GetRuntimeTypeName(array.ElementType)
            + (array.Rank == 1 ? "[]" : "[" + new string(',', array.Rank - 1) + "]"),
        IPointerTypeSymbol pointer => GetRuntimeTypeName(pointer.PointedAtType) + "*",
        IFunctionPointerTypeSymbol => type.ToDisplayString(),
        _ => type.MetadataName,
    };

    /// <summary>
    /// Explains a constraint failure for a type argument that was inferred from a data source's declared
    /// type, which a value of a more derived run-time type could satisfy (#7116). Source-generated mode
    /// emits a call for each type argument at compile time, so it cannot follow the values' run-time
    /// types the way reflection mode does with <c>MakeGenericMethod</c>; that would not be Native AOT
    /// compatible. TUnit0001 reports the same case at compile time.
    /// </summary>
    // Keep this wording in step with the analyzer's TUnit0001DeclaredType* strings in
    // src/TUnit.Analyzers/Resources.resx, which explain the same case at compile time.
    private static string DescribeDeclaredTypeInference(ITypeParameterSymbol typeParameter, ITypeSymbol typeArgument)
        => $". '{typeParameter.Name}' was inferred from the declared type '{typeArgument.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' of the data source, not from the run-time type of its values: "
            + "source-generated mode creates generic tests at compile time so that they stay Native AOT compatible. "
            + "Declare the data source with a type that satisfies the constraint, or list the type argument with [GenerateGenericTest].";

    private static bool HasConstraintViolation(ImmutableArray<ITypeParameterSymbol> typeParams, ITypeSymbol[] typeArguments, Compilation compilation)
        => TryFindConstraintViolation(typeParams, typeArguments, compilation, out _);

    /// <summary>
    /// Finds the first generic constraint of <paramref name="typeParams"/> that
    /// <paramref name="typeArguments"/> break, checked in the engine's order: struct, class, base
    /// type, interfaces, then new(). <paramref name="message"/> is <c>null</c> for a constraint that
    /// the engine reports without a specific message.
    /// </summary>
    /// <remarks>
    /// <paramref name="outerType"/> and <paramref name="outerTypeArguments"/> give the containing class's
    /// type arguments when <paramref name="typeParams"/> are a method's, so a method constraint naming a
    /// class type parameter is checked against that parameter's type argument.
    /// </remarks>
    private static bool TryFindConstraintViolation(ImmutableArray<ITypeParameterSymbol> typeParams, ITypeSymbol[] typeArguments, Compilation compilation, out string? message,
        INamedTypeSymbol? outerType = null, ITypeSymbol[]? outerTypeArguments = null)
        => TryFindConstraintViolation(typeParams, typeArguments, compilation, out message, out _, outerType, outerTypeArguments);

    /// <inheritdoc cref="TryFindConstraintViolation(ImmutableArray{ITypeParameterSymbol}, ITypeSymbol[], Compilation, out string?, INamedTypeSymbol?, ITypeSymbol[])"/>
    /// <param name="violatingIndex">The index of the type argument that breaks a constraint.</param>
    private static bool TryFindConstraintViolation(ImmutableArray<ITypeParameterSymbol> typeParams, ITypeSymbol[] typeArguments, Compilation compilation, out string? message,
        out int violatingIndex, INamedTypeSymbol? outerType = null, ITypeSymbol[]? outerTypeArguments = null)
    {
        violatingIndex = -1;
        var substitutionParams = typeParams;
        var substitutionArguments = typeArguments;
        if (outerType is { TypeParameters.Length: > 0 } && outerTypeArguments is { } outerArguments
            && outerArguments.Length == outerType.TypeParameters.Length)
        {
            substitutionParams = outerType.TypeParameters.AddRange(typeParams);
            substitutionArguments = outerArguments.Concat(typeArguments).ToArray();
        }

        for (var i = 0; i < typeParams.Length && i < typeArguments.Length; i++)
        {
            var typeParam = typeParams[i];
            var typeArg = typeArguments[i];

            // Nullable<T> is a value type but never satisfies 'struct'.
            if (typeParam.HasValueTypeConstraint
                && (!typeArg.IsValueType || typeArg.IsReferenceType || typeArg.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T))
            {
                message = $"Type '{GetRuntimeTypeName(typeArg)}' does not satisfy the 'struct' constraint for generic parameter '{typeParam.Name}'";
                violatingIndex = i;
                return true;
            }

            if (typeParam.HasReferenceTypeConstraint && !typeArg.IsReferenceType)
            {
                message = $"Type '{GetRuntimeTypeName(typeArg)}' does not satisfy the 'class' constraint for generic parameter '{typeParam.Name}'";
                violatingIndex = i;
                return true;
            }

            // The engine checks the base type constraint before interface constraints. A constraint
            // naming another type parameter (`where T : U`) is checked against U's type argument.
            foreach (var constraintType in typeParam.ConstraintTypes)
            {
                var substitutedConstraint = SubstituteTypeParameters(constraintType, substitutionParams, substitutionArguments, compilation);
                if (substitutedConstraint.TypeKind is not (TypeKind.Interface or TypeKind.TypeParameter or TypeKind.Error)
                    && !SatisfiesTypeConstraint(typeArg, substitutedConstraint, compilation))
                {
                    message = $"Type '{GetRuntimeTypeName(typeArg)}' does not satisfy the base type constraint '{GetRuntimeTypeName(substitutedConstraint)}' for generic parameter '{typeParam.Name}'";
                    violatingIndex = i;
                    return true;
                }
            }

            foreach (var constraintType in typeParam.ConstraintTypes)
            {
                var substitutedConstraint = SubstituteTypeParameters(constraintType, substitutionParams, substitutionArguments, compilation);
                if (substitutedConstraint.TypeKind == TypeKind.Interface
                    && !SatisfiesTypeConstraint(typeArg, substitutedConstraint, compilation))
                {
                    message = $"Type '{GetRuntimeTypeName(typeArg)}' does not implement interface '{GetRuntimeTypeName(substitutedConstraint)}' required for generic parameter '{typeParam.Name}'";
                    violatingIndex = i;
                    return true;
                }
            }
        }

        for (var i = 0; i < typeParams.Length && i < typeArguments.Length; i++)
        {
            if (typeParams[i].HasConstructorConstraint && !SatisfiesConstructorConstraint(typeArguments[i]))
            {
                message = null;
                violatingIndex = i;
                return true;
            }
        }

        message = null;
        return false;
    }

    private static ITypeSymbol SubstituteTypeParameters(
        ITypeSymbol type,
        TestMethodMetadata testMethod,
        ITypeSymbol[] classTypeArgs,
        ITypeSymbol[] methodTypeArgs)
    {
        // Handle direct type parameters
        if (type is ITypeParameterSymbol typeParam)
        {
            // Check if it's a class type parameter
            if (typeParam.ContainingSymbol is INamedTypeSymbol && testMethod.IsGenericType)
            {
                for (var i = 0; i < testMethod.TypeSymbol.TypeParameters.Length; i++)
                {
                    if (testMethod.TypeSymbol.TypeParameters[i].Name == typeParam.Name)
                    {
                        if (i < classTypeArgs.Length)
                        {
                            return classTypeArgs[i];
                        }
                    }
                }
            }

            // Check if it's a method type parameter
            for (var i = 0; i < testMethod.MethodSymbol.TypeParameters.Length; i++)
            {
                if (testMethod.MethodSymbol.TypeParameters[i].Name == typeParam.Name)
                {
                    if (i < methodTypeArgs.Length)
                    {
                        return methodTypeArgs[i];
                    }
                }
            }
        }

        // Handle arrays like T[] (e.g. a `params T[]` parameter)
        if (type is IArrayTypeSymbol arrayType)
        {
            var elementType = SubstituteTypeParameters(arrayType.ElementType, testMethod, classTypeArgs, methodTypeArgs);

            return SymbolEqualityComparer.Default.Equals(elementType, arrayType.ElementType)
                ? type
                : testMethod.CompilationContext.Compilation.CreateArrayTypeSymbol(elementType, arrayType.Rank);
        }

        // Handle generic types like IEnumerable<T>, Dictionary<TKey, TValue>, etc.
        if (type is INamedTypeSymbol { IsGenericType: true } namedType)
        {
            var substitutedTypeArgs = namedType.TypeArguments
                .Select(arg => SubstituteTypeParameters(arg, testMethod, classTypeArgs, methodTypeArgs))
                .ToArray();

            return namedType.OriginalDefinition.Construct(substitutedTypeArgs);
        }

        // Return the original type if no substitution is needed
        return type;
    }

    /// <summary>
    /// Whether the data source reads its rows from the test class instance (<c>IAccessesInstanceData</c>),
    /// such as <c>[InstanceMethodDataSource]</c>.
    /// </summary>
    private static bool AccessesInstanceData(AttributeData attribute)
        => attribute.AttributeClass?.AllInterfaces.Any(i => i.ToDisplayString() == "TUnit.Core.IAccessesInstanceData") == true;

    private static bool AreSameAttribute(AttributeData a1, AttributeData a2)
    {
        // Compare attributes by their constructor arguments and attribute class. The class is compared
        // as a constructed type, not by name: ClassDataSource<A> and ClassDataSource<B> share a name and
        // take no constructor arguments, yet each scopes a different instantiation (#7158).
        if (!SymbolEqualityComparer.Default.Equals(a1.AttributeClass, a2.AttributeClass))
        {
            return false;
        }

        if (a1.ConstructorArguments.Length != a2.ConstructorArguments.Length)
        {
            return false;
        }

        for (var i = 0; i < a1.ConstructorArguments.Length; i++)
        {
            if (!a1.ConstructorArguments[i].Equals(a2.ConstructorArguments[i]))
            {
                return false;
            }
        }

        // Named arguments tell attributes apart too: [MethodDataSource(nameof(Rows), Arguments = ...)] twice can
        // name different overloads of Rows, each scoping its own instantiation (#7208). They are matched by name,
        // since their written order carries no meaning, and array values by content.
        if (a1.NamedArguments.Length != a2.NamedArguments.Length)
        {
            return false;
        }

        foreach (var named in a1.NamedArguments)
        {
            var found = false;
            foreach (var other in a2.NamedArguments)
            {
                if (other.Key == named.Key)
                {
                    found = AreSameTypedConstant(named.Value, other.Value);
                    break;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Compares typed constants by value, and array constants element by element: Roslyn's
    /// <see cref="TypedConstant.Equals(TypedConstant)"/> compares an array's backing storage, so two separately
    /// written arrays with the same elements differ under it. The type is compared too, so empty arrays of
    /// different element types stay distinct.
    /// </summary>
    private static bool AreSameTypedConstant(TypedConstant first, TypedConstant second)
    {
        if (first.Kind != second.Kind || !SymbolEqualityComparer.Default.Equals(first.Type, second.Type))
        {
            return false;
        }

        if (first.Kind != TypedConstantKind.Array)
        {
            return first.Equals(second);
        }

        if (first.IsNull || second.IsNull)
        {
            return first.IsNull == second.IsNull;
        }

        if (first.Values.Length != second.Values.Length)
        {
            return false;
        }

        for (var i = 0; i < first.Values.Length; i++)
        {
            if (!AreSameTypedConstant(first.Values[i], second.Values[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static ITypeSymbol[]? InferTypesFromTypeInferringAttributes(IMethodSymbol method)
    {
        var inferredTypes = new Dictionary<string, ITypeSymbol>();
        var typeParameters = method.TypeParameters;

        // Look at each parameter to see if it has generic data source attributes we can infer types from
        foreach (var parameter in method.Parameters)
        {
            if (parameter.Type is ITypeParameterSymbol typeParam)
            {
                // Check if this parameter has attributes that implement IInfersType<T>
                foreach (var attr in parameter.GetAttributes())
                {
                    if (attr.AttributeClass != null)
                    {
                        // Look for IInfersType<T> in the attribute's interfaces
                        var infersTypeInterface = attr.AttributeClass.AllInterfaces
                            .FirstOrDefault(i => i.GloballyQualifiedNonGeneric() == "global::TUnit.Core.Interfaces.IInfersType" &&
                                                 i.IsGenericType &&
                                                 i.TypeArguments.Length == 1);

                        if (infersTypeInterface != null)
                        {
                            // Get the type argument from IInfersType<T>
                            var inferredType = infersTypeInterface.TypeArguments[0];

                            // Map this to the method's type parameter
                            inferredTypes[typeParam.Name] = inferredType;
                            break;
                        }
                    }
                }
            }
        }

        // Return null if we didn't infer all type parameters
        if (inferredTypes.Count != typeParameters.Length)
        {
            return null;
        }

        // Build the result array in the correct order
        var result = new ITypeSymbol[typeParameters.Length];
        for (var i = 0; i < typeParameters.Length; i++)
        {
            if (!inferredTypes.TryGetValue(typeParameters[i].Name, out var inferredType))
            {
                return null;
            }
            result[i] = inferredType;
        }

        return result;
    }

    private static ITypeSymbol[]? InferTypesFromTypedDataSourceForClass(INamedTypeSymbol classSymbol, IMethodSymbol method)
    {
        var inferredTypes = new Dictionary<string, ITypeSymbol>();
        var classTypeParameters = classSymbol.TypeParameters;

        // Look at each parameter to see if it has typed data source attributes
        foreach (var parameter in method.Parameters)
        {
            if (parameter.Type is ITypeParameterSymbol typeParam)
            {
                // Check if this is a class type parameter
                var isClassTypeParam = classTypeParameters.Any(ctp => ctp.Name == typeParam.Name);
                if (isClassTypeParam)
                {
                    // Check if this parameter has attributes that implement IInfersType<T>
                    foreach (var attr in parameter.GetAttributes())
                    {
                        if (attr.AttributeClass != null)
                        {
                            // Look for IInfersType<T> in the attribute's interfaces
                            var infersTypeInterface = attr.AttributeClass.AllInterfaces
                                .FirstOrDefault(i => i.GloballyQualifiedNonGeneric() == "global::TUnit.Core.Interfaces.IInfersType" &&
                                                     i.IsGenericType &&
                                                     i.TypeArguments.Length == 1);

                            if (infersTypeInterface != null)
                            {
                                // Get the type argument from IInfersType<T>
                                var inferredType = infersTypeInterface.TypeArguments[0];
                                inferredTypes[typeParam.Name] = inferredType;
                                break;
                            }

                            // Fall back to checking if it's a data source attribute with type info
                            if (attr.AttributeClass.IsOrInherits("global::TUnit.Core.AsyncDataSourceGeneratorAttribute"))
                            {
                                // Try to infer from the base type
                                var baseType = GetTypedDataSourceBase(attr.AttributeClass);
                                if (baseType is { TypeArguments.Length: > 0 })
                                {
                                    var dataSourceType = baseType.TypeArguments[0];
                                    inferredTypes[typeParam.Name] = dataSourceType;
                                    break;
                                }
                            }
                        }
                    }
                }
            }
        }

        // Return null if we didn't infer all class type parameters
        if (inferredTypes.Count != classTypeParameters.Length)
        {
            return null;
        }

        // Build the result array in the correct order
        var result = new ITypeSymbol[classTypeParameters.Length];
        for (var i = 0; i < classTypeParameters.Length; i++)
        {
            if (!inferredTypes.TryGetValue(classTypeParameters[i].Name, out var inferredType))
            {
                return null;
            }
            result[i] = inferredType;
        }

        return result;
    }

    /// <summary>
    /// The class type arguments that a class-level typed data source (<c>DataSourceGeneratorAttribute&lt;T...&gt;</c>)
    /// infers through the constructor: its type arguments, or the elements of a single tuple type argument, are
    /// the constructor parameters' types. Returns null for any other source, or when the types do not line up.
    /// </summary>
    private static ITypeSymbol[]? InferClassTypesFromTypedClassDataSource(INamedTypeSymbol classSymbol, INamedTypeSymbol attributeClass, Compilation compilation)
    {
        if (GetTypedDataSourceBase(attributeClass) is not { } typedBase)
        {
            return null;
        }

        // The source's rows bind to the constructor the shared rule selects (#7365): [TestConstructor], else the first
        // public constructor the row type fits. A single tuple type argument spreads across that many parameters.
        var valueTypes = typedBase.TypeArguments;
        var constructors = GetRowConstructors(classSymbol);
        var model = new RoslynTypeModel(compilation);
        var result = ConstructorRowInference.Select(model, constructors.Shapes, index =>
        {
            var parameterCount = constructors.Shapes[index].ParameterTypes.Count;
            if (parameterCount == 0)
            {
                return null;
            }

            var types = valueTypes.Length != parameterCount
                        && valueTypes is [INamedTypeSymbol { IsTupleType: true } tupleType]
                        && tupleType.TupleElements.Length == parameterCount
                ? tupleType.TupleElements.Select(static e => e.Type).ToImmutableArray()
                : valueTypes;
            return types.Length != parameterCount
                ? null
                : types.Select(static t => new ConstructorRowInference.Value<ITypeSymbol>(t, t is IArrayTypeSymbol)).ToArray();
        }, classSymbol.TypeParameters, objectType: null);

        return result.IsComplete ? result.TypeArguments!.Select(static t => t!).ToArray() : null;
    }

    private static INamedTypeSymbol? GetTypedDataSourceBase(INamedTypeSymbol attributeClass)
    {
        var current = attributeClass.BaseType;
        while (current != null)
        {
            if (current.IsGenericType)
            {
                var name = current.Name;
                var namespaceName = current.ContainingNamespace?.ToDisplayString();

                // Check for exact match of the typed base classes
                if (name is "DataSourceGeneratorAttribute" or "AsyncDataSourceGeneratorAttribute" &&
                    namespaceName?.Contains("TUnit.Core") == true)
                {
                    return current;
                }
            }
            current = current.BaseType;
        }
        return null;
    }

}

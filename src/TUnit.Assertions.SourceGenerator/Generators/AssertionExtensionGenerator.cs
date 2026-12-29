using TUnit.Core.SourceGenerator.Extensions;
using System.Globalization;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Assertions.SourceGenerator.Models;
using TUnit.SourceGeneration;

using TUnit.SourceGen.Shared;

namespace TUnit.Assertions.SourceGenerator.Generators;

/// <summary>
/// Source generator that creates extension methods for assertion classes decorated with [AssertionExtension].
/// Analyzes the constructors of assertion classes and generates corresponding extension methods that:
/// - Extend IAssertionSource&lt;T&gt;
/// - Build the expression string for error messages
/// - Instantiate the assertion with the provided parameters
/// </summary>
[Generator]
public sealed class AssertionExtensionGenerator : IIncrementalGenerator
{
    public const string AssertionExtensionStep = "AssertionExtensionData";

    /// <summary>
    /// The name of the trailing <c>bool</c> constructor parameter through which a negatable assertion
    /// receives its sense. The generated methods pass it themselves (<c>false</c> for the positive
    /// name, <c>true</c> for <c>NegatedMethodName</c>) and never expose it to the caller, so the two
    /// methods differ in behaviour and not only in name. It mirrors the <c>negated</c> parameter that
    /// <see cref="AssertionMethodGenerator"/> emits on the assertion classes it writes itself.
    /// </summary>
    private const string NegationParameterName = "negated";

    private static readonly DiagnosticDescriptor NegationParameterMissingRule = new(
        id: GeneratorDiagnosticIds.AssertionExtensionNegationParameterMissing,
        title: "Negatable assertion needs a negation parameter",
        messageFormat: "Assertion class '{0}' sets NegatedMethodName = \"{1}\", but its public constructors do not all end with a 'bool {2}' parameter. Add '{2}' as the last parameter of every public constructor and invert the assertion's result when it is true, or remove NegatedMethodName.",
        category: "TUnit.Assertions.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Without a negation parameter the generator cannot tell the negated assertion apart from the positive one, so the generated method would construct the same assertion under a different name and silently assert the positive condition.");

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // Find all classes decorated with [AssertionExtension]
        var assertionClassesOrDiagnostics = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                "TUnit.Assertions.Attributes.AssertionExtensionAttribute",
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, ct) => GetAssertionExtensionData(ctx, ct));

        var assertionClasses = assertionClassesOrDiagnostics
            .Where(static x => x.Data != null)
            .Select(static (x, _) => x.Data!)
            .WithTrackingName(AssertionExtensionStep);

        var diagnostics = assertionClassesOrDiagnostics
            .Where(static x => x.Diagnostic != null)
            .Select(static (x, _) => x.Diagnostic!);

        // Report diagnostics. Each one is located in the current compilation's syntax tree so that
        // #pragma and per-file .editorconfig severities still apply; an external-file location
        // has no SourceTree to read them from. Pairing each diagnostic (not the collected array)
        // with the compilation means this output only re-runs while there are diagnostics.
        context.RegisterSourceOutput(diagnostics.Combine(context.CompilationProvider), static (context, data) =>
        {
            context.ReportDiagnostic(data.Left.ToDiagnostic(data.Right));
        });

        // Generate extension methods for each assertion class
        context.RegisterSourceOutput(assertionClasses, static (context, data) => GenerateExtensionMethods(context, data));
    }

    private static (AssertionExtensionData? Data, DiagnosticInfo? Diagnostic) GetAssertionExtensionData(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        if (context.TargetSymbol is not INamedTypeSymbol classSymbol)
        {
            return default;
        }

        // Get the [AssertionExtension] attribute
        var attributeData = context.Attributes.FirstOrDefault();
        if (attributeData == null)
        {
            return default;
        }

        // Extract method name from attribute
        string? methodName = null;
        if (attributeData.ConstructorArguments.Length > 0)
        {
            methodName = attributeData.ConstructorArguments[0].Value.ToInvariantString();
        }

        if (string.IsNullOrEmpty(methodName))
        {
            return default;
        }

        // Extract optional negated method name and overload resolution priority
        string? negatedMethodName = null;
        int overloadPriority = 0;  // Default to 0
        foreach (var namedArg in attributeData.NamedArguments)
        {
            if (namedArg.Key == "NegatedMethodName")
            {
                negatedMethodName = namedArg.Value.Value.ToInvariantString();
            }
            else if (namedArg.Key == "OverloadResolutionPriority" && namedArg.Value.Value is int priority)
            {
                overloadPriority = priority;
            }
        }

        // Find the base Assertion<T> type to extract the type parameter
        var assertionBaseType = GetAssertionBaseType(classSymbol);
        if (assertionBaseType == null)
        {
            // Not an Assertion<T> - skip
            return default;
        }

        // Get all public constructors
        var constructors = classSymbol.Constructors
            .Where(c => c.DeclaredAccessibility == Accessibility.Public && !c.IsStatic)
            .ToImmutableArray();

        if (constructors.Length == 0)
        {
            return default;
        }

        // Everything below is flattened to strings so the pipeline model compares by value and
        // doesn't keep symbols (and their compilation) alive between runs.
        var typeParam = assertionBaseType.TypeArguments[0];
        var genericParams = new List<string>();
        var typeConstraints = new List<string>();

        if (classSymbol.IsGenericType && classSymbol.TypeParameters.Length > 0)
        {
            // The assertion class defines its own generic type parameters
            // e.g., GreaterThanAssertion<TValue> or CollectionContainsAssertion<TCollection, TItem>
            foreach (var typeParameter in classSymbol.TypeParameters)
            {
                genericParams.Add(typeParameter.Name);
                AddTypeConstraint(typeParameter, typeConstraints);
            }
        }
        else if (typeParam is ITypeParameterSymbol typeParamSymbol)
        {
            // The assertion class is not generic, but inherits from Assertion<T>
            // where T is a type parameter from the base class
            genericParams.Add(typeParamSymbol.Name);
            AddTypeConstraint(typeParamSymbol, typeConstraints);
        }

        var genericParamsString = genericParams.Count > 0 ? $"<{string.Join(", ", genericParams)}>" : "";
        var returnType = classSymbol.IsGenericType
            ? $"{classSymbol.Name}{genericParamsString}"
            : classSymbol.Name;

        var typeParamDisplay = typeParam.ToDisplayString();
        var receiverIsCovariantType = CovarianceHelper.IsCovariantCandidate(typeParam);
        var receiver = new ReceiverTypeData(
            typeParamDisplay,
            (typeParam as ITypeParameterSymbol)?.Name,
            receiverIsCovariantType,
            receiverIsCovariantType ? CovarianceHelper.GetConstraintTypeName(typeParamDisplay, typeParam) : null);

        // When the receiver type is a covariance candidate AND the assertion class declares its
        // own generic parameter(s), the covariant method signature is <TActual, T...>. Callers
        // that name the class's own arguments (e.g. a non-inferable lambda type) must then also
        // spell out the covariant TActual, because C# forbids partial type-argument specification.
        // To restore inference for the common exact-receiver call site, additionally emit a
        // pinned-receiver overload (IAssertionSource<TConcrete>) that omits TActual. The covariant
        // overload is kept so a more-derived static receiver can still bind. See issue #5922.
        //
        // The pinned overload is only emitted when at least one of the class's own type parameters
        // is NOT inferable from the constructor's value arguments. If every own type parameter is
        // inferable (e.g. a `T tag` value parameter), the caller writes no type arguments at all and
        // the covariant overload binds on its own — the pinned overload would be pure dead weight.
        // Excluding that case also keeps the two overloads arity-disjoint (pinned <T...> vs covariant
        // <TActual, T...>), so they are never both applicable and no OverloadResolutionPriority
        // tiebreaker is required.
        var hasOwnGenerics = classSymbol.IsGenericType && classSymbol.TypeParameters.Length > 0;
        var receiverIsCovariantCandidate = receiverIsCovariantType && hasOwnGenerics;
        var ownTypeParameters = classSymbol.TypeParameters;

        // The class's docs describe the assertion, so only a documented class shares docs at all.
        var classDocumentationId = GetDocumentationId(classSymbol, cancellationToken);

        // A negated method is only honest if the assertion can tell the two senses apart, which it
        // does through a trailing `bool negated` constructor parameter. Look for it only when the
        // attribute asks for a negated method, so a class that never mentions NegatedMethodName keeps
        // whatever a parameter of that name means to it today.
        var wantsNegation = !string.IsNullOrEmpty(negatedMethodName);

        var validConstructors = new List<IMethodSymbol>();
        foreach (var constructor in constructors)
        {
            if (IsValidConstructor(constructor))
            {
                validConstructors.Add(constructor);
            }
        }

        // Negation support is decided for the class as a whole, before any signature is trimmed.
        // Deciding it per constructor would strip the negation parameter from the constructors
        // that do accept it while the class is being rejected, and the stripped positive method
        // can then collide with another constructor's: C(context) and C(context, bool negated)
        // would both generate the same positive signature.
        DiagnosticInfo? diagnostic = null;
        if (wantsNegation && validConstructors.Count > 0)
        {
            foreach (var constructor in validConstructors)
            {
                if (AcceptsNegation(constructor))
                {
                    continue;
                }

                // Emitting the negated method anyway would construct the positive assertion under
                // the negated name, so it would silently assert the positive condition: a test
                // calling the negated method would pass exactly when the positive one does.
                // Report instead, and emit the positive surface unchanged.
                diagnostic = DiagnosticInfo.Create(
                    NegationParameterMissingRule,
                    GetAttributeLocation(context, attributeData),
                    classSymbol.Name,
                    negatedMethodName!,
                    NegationParameterName);
                negatedMethodName = null;
                wantsNegation = false;
                break;
            }
        }

        var constructorData = new List<ConstructorData>();
        foreach (var constructor in validConstructors)
        {

            // The pinned overload only earns its place when a non-inferable own type parameter forces
            // the caller to name type arguments; otherwise it is redundant with the covariant overload.
            var emitPinned = receiverIsCovariantCandidate
                && !CovarianceHelper.OwnGenericsAreInferable(constructor, ownTypeParameters);

            // When wantsNegation survived the class-wide check above, every constructor here
            // accepts the parameter.
            var acceptsNegation = wantsNegation;

            // The generated methods supply the negation argument themselves, so it is not a parameter
            // of theirs: drop it from the signature, the expression string and the inherited docs.
            var valueParameters = constructor.Parameters.Skip(1);
            if (acceptsNegation)
            {
                valueParameters = valueParameters.Take(constructor.Parameters.Length - 2);
            }

            constructorData.Add(new ConstructorData(
                valueParameters.Select(p => new ParameterData(
                    p.Name,
                    p.Type.ToDisplayString(),
                    p.HasExplicitDefaultValue ? DefaultValueFormatter.FormatDefaultValue(p.ExplicitDefaultValue, p.Type) : null)).ToImmutableEquatableArray(),
                GetForwardedAttributes(constructor, classSymbol),
                emitPinned,
                classDocumentationId is null ? null : GetDocumentationId(constructor, cancellationToken),
                constructor.Parameters[0].Name,
                acceptsNegation));
        }

        return (new AssertionExtensionData(
            SymbolEqualityComparer.Default.Equals(classSymbol.ContainingAssembly, assertionBaseType.ContainingAssembly),
            classSymbol.Name,
            NamespaceHelper.GetNamespaceOrNull(classSymbol.ContainingNamespace),
            methodName!,
            negatedMethodName,
            overloadPriority,
            returnType,
            genericParams.ToImmutableEquatableArray(),
            typeConstraints.ToImmutableEquatableArray(),
            receiver,
            constructorData.ToImmutableEquatableArray(),
            classDocumentationId
        ), diagnostic);
    }

    /// <summary>
    /// Whether the constructor ends with the <c>bool negated</c> parameter that lets the assertion
    /// invert itself, so the generator can supply the sense instead of only changing the name.
    /// </summary>
    private static bool AcceptsNegation(IMethodSymbol constructor)
    {
        // Parameter 0 is the AssertionContext<T>, so a negation parameter needs a second parameter.
        if (constructor.Parameters.Length < 2)
        {
            return false;
        }

        var last = constructor.Parameters[constructor.Parameters.Length - 1];
        return last.Type.SpecialType == SpecialType.System_Boolean
            && last.RefKind == RefKind.None
            && !last.IsParams
            && string.Equals(last.Name, NegationParameterName, StringComparison.Ordinal);
    }

    /// <summary>
    /// The [AssertionExtension] application itself, so the diagnostic lands on the attribute that
    /// asked for the negated method rather than on the whole class.
    /// </summary>
    private static Location GetAttributeLocation(GeneratorAttributeSyntaxContext context, AttributeData attributeData)
        => attributeData.ApplicationSyntaxReference is { } reference
            ? Location.Create(reference.SyntaxTree, reference.Span)
            : context.TargetNode.GetLocation();

    /// <summary>
    /// The symbol's documentation ID as the XML documentation file names it, or null if it is undocumented.
    /// </summary>
    private static string? GetDocumentationId(ISymbol symbol, CancellationToken cancellationToken)
    {
        // Unlike for [GenerateAssertion] source methods, no accessibility check is needed: only public
        // constructors get an extension, and a package exposes types whatever their accessibility, so
        // both crefs resolve from a package, as pinned by
        // AssertionExtensionXmlDocsTests.DocumentedAssertionExtension_InheritdocCrefsResolveFromPackage.
        if (string.IsNullOrWhiteSpace(symbol.GetDocumentationCommentXml(cancellationToken: cancellationToken)))
        {
            return null;
        }

        // The member name exactly as the XML documentation file writes it, which is what an IDE looks up.
        var documentationId = symbol.GetDocumentationCommentId();
        return string.IsNullOrEmpty(documentationId) ? null : documentationId;
    }

    private static void AddTypeConstraint(ITypeParameterSymbol typeParameter, List<string> typeConstraints)
    {
        var constraints = new List<string>();
        if (typeParameter.HasReferenceTypeConstraint)
        {
            constraints.Add("class");
        }
        // 'unmanaged' also sets HasValueTypeConstraint; 'struct, unmanaged' is CS0449 (#6471)
        if (typeParameter.HasValueTypeConstraint && !typeParameter.HasUnmanagedTypeConstraint)
        {
            constraints.Add("struct");
        }
        if (typeParameter.HasUnmanagedTypeConstraint)
        {
            constraints.Add("unmanaged");
        }
        if (typeParameter.HasNotNullConstraint)
        {
            constraints.Add("notnull");
        }
        foreach (var constraintType in typeParameter.ConstraintTypes)
        {
            constraints.Add(constraintType.ToDisplayString());
        }
        if (typeParameter.HasConstructorConstraint)
        {
            constraints.Add("new()");
        }

        if (constraints.Count > 0)
        {
            typeConstraints.Add($"where {typeParameter.Name} : {string.Join(", ", constraints)}");
        }
    }

    /// <summary>
    /// The attributes that tell a caller something, so the generated method carries them as the source does: the same
    /// ones that the [GenerateAssertion] generator passes on. One on the constructor wins over one on the class, except
    /// that an [Obsolete] error on the class wins over a warning on the constructor, as for a caller of the constructor.
    /// </summary>
    private static ImmutableEquatableArray<string> GetForwardedAttributes(IMethodSymbol constructor, INamedTypeSymbol classSymbol)
    {
        const string CodeAnalysis = "System.Diagnostics.CodeAnalysis";
        var forwarded = new List<string>();

        AddRequires("RequiresUnreferencedCodeAttribute", "RequiresUnreferencedCode");
        AddRequires("RequiresDynamicCodeAttribute", "RequiresDynamicCode");

        var onConstructor = FindIn(constructor.GetAttributes(), "System", "ObsoleteAttribute");
        var onClass = FindIn(classSymbol.GetAttributes(), "System", "ObsoleteAttribute");
        if ((onClass is not null && IsError(onClass) && (onConstructor is null || !IsError(onConstructor)) ? onClass : onConstructor ?? onClass) is { } obsolete)
        {
            forwarded.Add(AttributeForwardingFormatters.FormatObsolete(obsolete, "global::"));
        }

        if (Find("System.ComponentModel", "EditorBrowsableAttribute") is { } editorBrowsable)
        {
            forwarded.Add(AttributeForwardingFormatters.FormatEditorBrowsable(editorBrowsable, "global::"));
        }

        return forwarded.ToImmutableEquatableArray();

        void AddRequires(string attributeName, string emittedName)
        {
            if (Find(CodeAnalysis, attributeName) is { ConstructorArguments.Length: > 0 } requires
                && requires.ConstructorArguments[0].Value is string message
                && message.Length > 0)
            {
                var url = requires.NamedArguments.FirstOrDefault(argument => argument.Key == "Url").Value.Value is string link
                    ? $", Url = {SymbolDisplay.FormatLiteral(link, quote: true)}"
                    : "";
                forwarded.Add($"[global::{CodeAnalysis}.{emittedName}({SymbolDisplay.FormatLiteral(message, quote: true)}{url})]");
            }
        }

        AttributeData? Find(string attributeNamespace, string name)
            => FindIn(constructor.GetAttributes(), attributeNamespace, name) ?? FindIn(classSymbol.GetAttributes(), attributeNamespace, name);

        static bool IsError(AttributeData obsolete)
            => obsolete.ConstructorArguments.Length > 1 && obsolete.ConstructorArguments[1].Value is true;

        static AttributeData? FindIn(ImmutableArray<AttributeData> attributes, string attributeNamespace, string name)
            => attributes.FirstOrDefault(attr => attr.AttributeClass is { } attributeClass
                && attributeClass.Name == name
                && attributeClass.ContainingNamespace?.ToDisplayString() == attributeNamespace);
    }

    private static INamedTypeSymbol? GetAssertionBaseType(INamedTypeSymbol classSymbol)
    {
        var currentType = classSymbol.BaseType;
        while (currentType != null)
        {
            if (currentType.Name == "Assertion" &&
                currentType.ContainingNamespace?.ToDisplayString() == "TUnit.Assertions.Core" &&
                currentType.TypeArguments.Length == 1)
            {
                return currentType;
            }
            currentType = currentType.BaseType;
        }
        return null;
    }

    private static void GenerateExtensionMethods(SourceProductionContext context, AssertionExtensionData data)
    {
        var sourceBuilder = new StringBuilder();

        // Header
        sourceBuilder.AppendLine("// <auto-generated/>");
        sourceBuilder.AppendLine("#pragma warning disable");
        sourceBuilder.AppendLine("#nullable enable");
        sourceBuilder.AppendLine();
        sourceBuilder.AppendLine("using System;");
        sourceBuilder.AppendLine("using System.Runtime.CompilerServices;");
        sourceBuilder.AppendLine("using TUnit.Assertions.Core;");
        sourceBuilder.AppendLine("using TUnit.Assertions.Enums;");

        // Add using for the assertion class's namespace if different
        var assertionNamespace = data.ClassNamespace;
        if (!string.IsNullOrEmpty(assertionNamespace) && assertionNamespace != "TUnit.Assertions.Extensions")
        {
            sourceBuilder.AppendLine($"using {assertionNamespace};");
        }

        sourceBuilder.AppendLine();

        // Namespace

        sourceBuilder.AppendLine($"namespace TUnit.Assertions.Extensions;");
        sourceBuilder.AppendLine();

        // Extension class
        var extensionClassName = $"{data.ClassName}Extensions";
        sourceBuilder.AppendLine($"/// <summary>");
        sourceBuilder.AppendLine($"/// Generated extension methods for {data.ClassName}.");
        sourceBuilder.AppendLine($"/// </summary>");
        sourceBuilder.AppendLine($"public static partial class {extensionClassName}");
        sourceBuilder.AppendLine("{");

        // Generate extension methods for each (valid) constructor. The pinned-receiver decision
        // is made in the transform; see GetAssertionExtensionData.
        foreach (var constructor in data.Constructors)
        {
            // Generate positive assertion method
            EmitMethod(sourceBuilder, data, constructor, negated: false, constructor.EmitPinned);

            // Generate negated assertion method if requested. A constructor that does not take the
            // negation parameter cannot produce a method that actually negates, so none is emitted;
            // the transform has already reported that as TUNITGEN009.
            if (!string.IsNullOrEmpty(data.NegatedMethodName) && constructor.AcceptsNegation)
            {
                EmitMethod(sourceBuilder, data, constructor, negated: true, constructor.EmitPinned);
            }
        }

        sourceBuilder.AppendLine("}");

        // Add source to compilation
        var fileName = $"{data.ClassName}.Extensions.g.cs";
        context.AddSource(fileName, sourceBuilder.ToString());
    }

    /// <summary>
    /// Emits the covariant extension method and, when <paramref name="emitPinned"/> is set, the
    /// inference-friendly pinned-receiver overload alongside it.
    /// </summary>
    private static void EmitMethod(
        StringBuilder sourceBuilder,
        AssertionExtensionData data,
        ConstructorData constructor,
        bool negated,
        bool emitPinned)
    {
        GenerateExtensionMethod(sourceBuilder, data, constructor, negated, isNullableOverload: false);
        if (emitPinned)
        {
            GenerateExtensionMethod(sourceBuilder, data, constructor, negated, isNullableOverload: false, pinnedReceiver: true);
        }
    }

    private static bool IsValidConstructor(IMethodSymbol constructor)
    {
        // Must have at least one parameter
        if (constructor.Parameters.Length == 0)
        {
            return false;
        }

        // First parameter must be AssertionContext<T>
        var firstParam = constructor.Parameters[0];
        if (firstParam.Type is not INamedTypeSymbol firstParamType)
        {
            return false;
        }

        return firstParamType.Name == "AssertionContext" &&
               firstParamType.ContainingNamespace?.ToDisplayString() == "TUnit.Assertions.Core" &&
               firstParamType.TypeArguments.Length == 1;
    }

    private static void GenerateExtensionMethod(
        StringBuilder sourceBuilder,
        AssertionExtensionData data,
        ConstructorData constructor,
        bool negated,
        bool isNullableOverload,
        bool pinnedReceiver = false)
    {
        var methodName = negated ? data.NegatedMethodName : data.MethodName;
        var receiver = data.ReceiverType;

        // The first parameter (AssertionContext<T>) is already skipped by the transform
        var additionalParams = constructor.Parameters;
        var genericParams = data.GenericParams;
        var typeConstraints = data.TypeConstraints;

        // Build method signature
        sourceBuilder.AppendLine();
        if (!negated && data.ClassDocumentationId is { } classDocumentationId)
        {
            // The class lends its summary, remarks and type parameters (the method declares the class's
            // own), the wrapped constructor its exceptions and its parameters except the context, whose
            // name is an identifier and so needs no escaping in the XPath. Rider expands only the first
            // inheritdoc, so the class comes first. A negated method keeps the placeholder, as the class
            // describes the positive assertion. Documentation ID crefs are copied without binding, so
            // generic classes need no cref syntax.
            sourceBuilder.AppendLine($"    /// <inheritdoc cref=\"{classDocumentationId}\" path=\"/*[self::summary or self::remarks or self::typeparam]\"/>");
            if (constructor.DocumentationId is { } constructorDocumentationId)
            {
                // The negation parameter is not a parameter of the generated method either, so its
                // <param> docs are excluded alongside the context's.
                var excludedParameters = constructor.AcceptsNegation
                    ? $"not(@name='{constructor.ContextParameterName}') and not(@name='{NegationParameterName}')"
                    : $"not(@name='{constructor.ContextParameterName}')";
                sourceBuilder.AppendLine($"    /// <inheritdoc cref=\"{constructorDocumentationId}\" path=\"/*[(self::param and {excludedParameters}) or self::exception]\"/>");
            }
        }
        else
        {
            sourceBuilder.AppendLine("    /// <summary>");
            sourceBuilder.AppendLine($"    /// Extension method for {data.ClassName}.");
            sourceBuilder.AppendLine("    /// </summary>");
        }

        // [RequiresUnreferencedCode], [RequiresDynamicCode], [Obsolete] and [EditorBrowsable], as on the source.
        foreach (var attribute in constructor.ForwardedAttributes)
        {
            sourceBuilder.AppendLine($"    {attribute}");
        }

        // Add OverloadResolutionPriority attribute if specified
        // For nullable overloads (generic with class constraint), increase priority by 1
        // so they're preferred over the base nullable overload when source is non-nullable.
        // The pinned-receiver overload intentionally shares the same priority as its covariant
        // sibling (the priority is not pinnedReceiver-aware): the two are arity-disjoint and never
        // both applicable, so the C# "more specific receiver" rule is the tiebreaker, not ORP.
        var effectivePriority = data.OverloadResolutionPriority;
        if (isNullableOverload)
        {
            effectivePriority += 1;
        }

        if (effectivePriority > 0)
        {
            sourceBuilder.AppendLine($"    [global::System.Runtime.CompilerServices.OverloadResolutionPriority({effectivePriority.ToString(CultureInfo.InvariantCulture)})]");
        }

        // Method declaration
        var returnType = data.ReturnType;

        // The extension method extends IAssertionSource<T> where T is the type argument
        // from the Assertion<T> base class.
        string sourceType;
        string? genericTypeParam = null;
        string? genericConstraint = null;

        // pinnedReceiver suppresses covariance so the receiver is pinned to the concrete type
        // (IAssertionSource<TConcrete>), dropping the TActual parameter for inference-friendly call sites.
        var isCovariantCandidate = !isNullableOverload && !pinnedReceiver
            && receiver.IsCovariantCandidate;
        var typeParamDisplay = receiver.Display;

        if (isNullableOverload)
        {
            // For nullable reference types, we can't use two separate overloads for T and T?
            // because NRT annotations are erased at runtime - they're the same type to the CLR.
            // Instead, just use the nullable version and accept both nullable and non-nullable sources.
            sourceType = $"IAssertionSource<{typeParamDisplay}>";
            genericTypeParam = null;
            genericConstraint = null;
        }
        else if (receiver.TypeParameterName is { } baseTypeParamName)
        {
            sourceType = $"IAssertionSource<{baseTypeParamName}>";
        }
        else if (isCovariantCandidate)
        {
            var covariantParam = CovarianceHelper.GetCovariantTypeParamName(genericParams);
            sourceType = $"IAssertionSource<{covariantParam}>";
            genericTypeParam = covariantParam;
            genericConstraint = $"where {covariantParam} : {receiver.CovariantConstraintTypeName}";
        }
        else
        {
            sourceType = $"IAssertionSource<{typeParamDisplay}>";
        }

        sourceBuilder.Append($"    public static {returnType} {methodName}");

        // Merge the covariant receiver-type parameter (if any) with the assertion class's own
        // type parameters into a single generic parameter list. Emitting them as two adjacent
        // <X><Y> blocks produces invalid C# when both are present (e.g. an Assertion<Concrete>
        // subclass that also declares its own <T>: the receiver-type covariance adds TActual,
        // the class adds T, and the method signature must be <TActual, T>, not <TActual><T>).
        var methodGenericParams = new List<string>();
        if (genericTypeParam != null)
        {
            methodGenericParams.Add(genericTypeParam);
        }
        methodGenericParams.AddRange(genericParams);
        if (methodGenericParams.Count > 0)
        {
            sourceBuilder.Append($"<{string.Join(", ", methodGenericParams)}>");
        }
        sourceBuilder.Append("(");
        sourceBuilder.Append($"this {sourceType} source");

        // Add additional parameters
        foreach (var param in additionalParams)
        {
            sourceBuilder.Append($", {param.Type} {param.Name}");

            // Add default value if present
            if (param.DefaultValue is { } defaultValue)
            {
                sourceBuilder.Append($" = {defaultValue}");
            }
        }

        // Add CallerArgumentExpression parameters for better error messages
        for (int i = 0; i < additionalParams.Count; i++)
        {
            var param = additionalParams[i];
            sourceBuilder.Append($", [CallerArgumentExpression(nameof({param.Name}))] string? {param.Name}Expression = null");
        }

        sourceBuilder.Append(")");

        // Add type constraints on new line if any
        var allConstraints = new List<string>(typeConstraints);
        if (genericConstraint != null)
        {
            allConstraints.Add(genericConstraint);
        }

        if (allConstraints.Count > 0)
        {
            sourceBuilder.AppendLine();
            sourceBuilder.Append($"        {string.Join(' ', allConstraints)}");
        }

        sourceBuilder.AppendLine();
        sourceBuilder.AppendLine("    {");

        // Consumer assemblies only have access to the public builder.
        if (data.IsBuiltIn && additionalParams.Count <= 2)
        {
            var arguments = string.Concat(additionalParams.Select(p => $", {p.Name}Expression"));
            sourceBuilder.AppendLine($"        source.Context.AppendCall(\"{methodName}\"{arguments});");
        }
        else
        {
            // Build expression string for error messages
            // Only include parameters that were actually provided (non-null expressions)
            sourceBuilder.Append($"        source.Context.ExpressionBuilder.Append(\".{methodName}(\");");
            if (additionalParams.Count == 1)
            {
                sourceBuilder.AppendLine();
                sourceBuilder.AppendLine($"        source.Context.ExpressionBuilder.Append({additionalParams[0].Name}Expression);");
            }
            else if (additionalParams.Count > 0)
            {
                sourceBuilder.AppendLine();
                sourceBuilder.AppendLine("        var added = false;");
                foreach (var param in additionalParams)
                {
                    sourceBuilder.AppendLine($"        if ({param.Name}Expression != null)");
                    sourceBuilder.AppendLine("        {");
                    sourceBuilder.AppendLine("            source.Context.ExpressionBuilder.Append(added ? \", \" : \"\");");
                    sourceBuilder.AppendLine($"            source.Context.ExpressionBuilder.Append({param.Name}Expression);");
                    sourceBuilder.AppendLine($"            added = true;");
                    sourceBuilder.AppendLine("        }");
                }
            }
            sourceBuilder.AppendLine("        source.Context.ExpressionBuilder.Append(\")\");");
        }

        // Construct and return the assertion
        sourceBuilder.Append($"        return new {data.ClassName}");
        if (genericParams.Count > 0)
        {
            sourceBuilder.Append($"<{string.Join(", ", genericParams)}>");
        }
        sourceBuilder.Append("(");

        if (isNullableOverload)
        {
            sourceBuilder.Append("source.Context.AsNullable()");
        }
        else if (isCovariantCandidate)
        {
            sourceBuilder.Append(CovarianceHelper.GetCovariantContextExpr(typeParamDisplay));
        }
        else
        {
            sourceBuilder.Append("source.Context");
        }

        foreach (var param in additionalParams)
        {
            sourceBuilder.Append($", {param.Name}");
        }

        // The sense of the assertion, which the caller never supplies: this is what makes the
        // negated method assert the opposite of the positive one rather than merely rename it.
        if (constructor.AcceptsNegation)
        {
            sourceBuilder.Append($", {NegationParameterName}: {(negated ? "true" : "false")}");
        }

        sourceBuilder.AppendLine(");");
        sourceBuilder.AppendLine("    }");
    }

    /// <summary>
    /// Pipeline model for one [AssertionExtension] class. Holds only strings and value types so
    /// it compares by value across compilations and never roots a compilation.
    /// </summary>
    private sealed record AssertionExtensionData(
        bool IsBuiltIn,
        string ClassName,
        string? ClassNamespace,
        string MethodName,
        string? NegatedMethodName,
        int OverloadResolutionPriority,
        string ReturnType,
        ImmutableEquatableArray<string> GenericParams,
        ImmutableEquatableArray<string> TypeConstraints,
        ReceiverTypeData ReceiverType,
        ImmutableEquatableArray<ConstructorData> Constructors,
        string? ClassDocumentationId
    );

    /// <summary>
    /// The <c>T</c> of the <c>Assertion&lt;T&gt;</c> base type, i.e. the extension receiver type.
    /// </summary>
    private sealed record ReceiverTypeData(
        string Display,
        string? TypeParameterName,
        bool IsCovariantCandidate,
        string? CovariantConstraintTypeName
    );

    /// <summary>
    /// A valid public constructor, with its leading <c>AssertionContext&lt;T&gt;</c> parameter removed.
    /// </summary>
    private sealed record ConstructorData(
        ImmutableEquatableArray<ParameterData> Parameters,
        ImmutableEquatableArray<string> ForwardedAttributes,
        bool EmitPinned,
        string? DocumentationId,
        string ContextParameterName,
        bool AcceptsNegation
    );

    private sealed record ParameterData(
        string Name,
        string Type,
        string? DefaultValue
    );
}

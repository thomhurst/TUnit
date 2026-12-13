using System.Globalization;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using TUnit.Analyzers.Extensions;
using TUnit.Analyzers.Helpers;

namespace TUnit.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class TestDataAnalyzer : ConcurrentDiagnosticAnalyzer
{
    private static readonly SymbolDisplayFormat TestDataTypeDisplayFormat =
        new(
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
            genericsOptions: SymbolDisplayFormat.MinimallyQualifiedFormat.GenericsOptions,
            memberOptions: SymbolDisplayFormat.MinimallyQualifiedFormat.MemberOptions,
            parameterOptions: SymbolDisplayFormat.MinimallyQualifiedFormat.ParameterOptions,
            miscellaneousOptions: SymbolDisplayFormat.MinimallyQualifiedFormat.MiscellaneousOptions);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(
            Rules.WrongArgumentTypeTestData,
            Rules.GenericTypeArgumentInferredFromDeclaredType,
            Rules.NoTestDataProvided,
            Rules.MethodParameterBadNullability,
            Rules.MethodMustBeParameterless,
            Rules.MethodMustBeStatic,
            Rules.MethodMustBePublic,
            Rules.NoMethodFound,
            Rules.MethodMustReturnData,
            Rules.TooManyArgumentsInTestMethod,
            Rules.PropertyRequiredNotSet,
            Rules.MustHavePropertySetter,
            Rules.ReturnFunc,
            Rules.MatrixDataSourceAttributeRequired,
            Rules.TooManyArguments,
            Rules.InstanceMethodSource,
            Rules.PotentialEmptyDataSource,
            Rules.AmbiguousMethodDataSourceOverload
        );

    protected override void InitializeInternal(AnalysisContext context)
    {
        context.RegisterSymbolAction(AnalyzeMethod, SymbolKind.Method);
        context.RegisterSymbolAction(AnalyzeClass, SymbolKind.NamedType);
        context.RegisterSymbolAction(AnalyzeProperty, SymbolKind.Property);
    }

    private void AnalyzeMethod(SymbolAnalysisContext context)
    {
        if (context.Symbol is not IMethodSymbol methodSymbol)
        {
            return;
        }

        if (methodSymbol.IsAbstract)
        {
            return;
        }

        if (!methodSymbol.IsTestMethod(context.Compilation))
        {
            return;
        }

        var attributes = methodSymbol.GetAttributes();

        Analyze(context, attributes, methodSymbol.Parameters.WithoutTestMethodCancellationTokens(), null, methodSymbol.ContainingType);
    }

    private void AnalyzeProperty(SymbolAnalysisContext context)
    {
        if (context.Symbol is not IPropertySymbol propertySymbol)
        {
            return;
        }

        if (propertySymbol.IsAbstract)
        {
            return;
        }

        var attributes = propertySymbol.GetAttributes();

        // Only data source attributes are analyzed; most properties have none at all.
        if (attributes.IsEmpty)
        {
            return;
        }

        // An instance property declared on an abstract class has its data source member resolved on the concrete
        // class at run time (#7551), so its method data sources are checked from each concrete class instead.
        Analyze(context, attributes, ImmutableArray<IParameterSymbol>.Empty, propertySymbol,
            propertySymbol.ContainingType,
            skipMethodDataSources: IsResolvedOnDerivedClass(propertySymbol));
    }

    private static bool IsResolvedOnDerivedClass(IPropertySymbol propertySymbol)
    {
        return propertySymbol is { IsStatic: false, IsAbstract: false, ContainingType.IsAbstract: true };
    }

    private void AnalyzeInheritedProperties(SymbolAnalysisContext context, INamedTypeSymbol namedTypeSymbol)
    {
        // A property a more derived type declares again (hidden with `new` or overridden) supplies the data instead,
        // as both runtime modes read it, so the base property is not checked.
        // Only public declarations replace a base property: runtime metadata reads public properties.
        static IEnumerable<string> PublicNames(IEnumerable<IPropertySymbol> properties)
            => properties.Where(static p => p.DeclaredAccessibility == Accessibility.Public).Select(static p => p.Name);

        var declaredNames = new HashSet<string>(PublicNames(namedTypeSymbol.GetMembers().OfType<IPropertySymbol>()));
        for (var baseType = namedTypeSymbol.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            var baseProperties = baseType.GetMembers().OfType<IPropertySymbol>().ToArray();
            if (!baseType.IsAbstract)
            {
                declaredNames.UnionWith(PublicNames(baseProperties));
                continue;
            }

            foreach (var propertySymbol in baseProperties)
            {
                if (declaredNames.Contains(propertySymbol.Name) || !IsResolvedOnDerivedClass(propertySymbol))
                {
                    continue;
                }

                var attributes = propertySymbol.GetAttributes();

                if (attributes.IsEmpty)
                {
                    continue;
                }

                Analyze(context, attributes, ImmutableArray<IParameterSymbol>.Empty, propertySymbol,
                    namedTypeSymbol, methodDataSourcesOnly: true);
            }

            declaredNames.UnionWith(PublicNames(baseProperties));
        }
    }


    private void AnalyzeClass(SymbolAnalysisContext context)
    {
        if (context.Symbol is not INamedTypeSymbol namedTypeSymbol)
        {
            return;
        }

        if (namedTypeSymbol.IsAbstract)
        {
            return;
        }

        AnalyzeInheritedProperties(context, namedTypeSymbol);

        var attributes = namedTypeSymbol.GetAttributes();

        // Only data source attributes are analyzed; without any attributes there is nothing to check.
        if (attributes.IsEmpty)
        {
            return;
        }

        // Check if it's a test class or has data source attributes
        var hasDataSourceAttribute = attributes.Any(a => 
        {
            var currentType = a.AttributeClass;
            while (currentType != null)
            {
                if (currentType.Name.Contains("DataSource") || currentType.Name == "ArgumentsAttribute")
                {
                    return true;
                }
                currentType = currentType.BaseType;
            }
            return false;
        });
        
        if (!hasDataSourceAttribute && !namedTypeSymbol.IsTestClass(context.Compilation))
        {
            return;
        }

        // With several public constructors and no [TestConstructor], each class row builds the instance with the first
        // constructor it fits, as both runtime modes choose it (ConstructorRowInference, #7365). Report a row only when
        // it fits none of them, with the first constructor's diagnostics.
        var publicConstructors = namedTypeSymbol.InstanceConstructors
            .Where(static c => c.DeclaredAccessibility == Accessibility.Public)
            .ToArray();
        if (publicConstructors.Length > 1 && !publicConstructors.Any(static c => c.GetAttributes().Any(static a =>
                a.AttributeClass?.ToDisplayString() == "TUnit.Core.TestConstructorAttribute")))
        {
            foreach (var attribute in attributes)
            {
                List<Diagnostic>? firstDiagnostics = null;
                List<Diagnostic>? fittingDiagnostics = null;
                foreach (var constructor in publicConstructors)
                {
                    var diagnostics = new List<Diagnostic>();
                    var collecting = new SymbolAnalysisContext(context.Symbol, context.Compilation, context.Options,
                        diagnostics.Add, _ => true, context.CancellationToken);
                    Analyze(collecting, ImmutableArray.Create(attribute), constructor.Parameters, null, namedTypeSymbol);
                    firstDiagnostics ??= diagnostics;

                    // Warnings (such as mutable reference rows) do not decide whether a row fits the constructor.
                    if (!diagnostics.Any(static d => d.Severity == DiagnosticSeverity.Error))
                    {
                        fittingDiagnostics = diagnostics;
                        break;
                    }
                }

                foreach (var diagnostic in fittingDiagnostics ?? firstDiagnostics ?? [])
                {
                    context.ReportDiagnostic(diagnostic);
                }
            }

            return;
        }

        var parameters = namedTypeSymbol.GetTestConstructor()?.Parameters ??
                         ImmutableArray<IParameterSymbol>.Empty;

        Analyze(context, attributes, parameters, null, namedTypeSymbol);
    }

    private void Analyze(SymbolAnalysisContext context,
        ImmutableArray<AttributeData> attributes,
        ImmutableArray<IParameterSymbol> parameters,
        IPropertySymbol? propertySymbol,
        INamedTypeSymbol testClassType,
        bool skipMethodDataSources = false,
        bool methodDataSourcesOnly = false)
    {
        var dataSourceInterface = context.Compilation.GetTypeByMetadataName(WellKnown.AttributeFullyQualifiedClasses.IDataSourceAttribute.WithoutGlobalPrefix);
        
        var dataAttributes = attributes.Where(x =>
            {
                if (x.AttributeClass == null)
                {
                    return false;
                }

                var attributeClass = x.AttributeClass;
                
                // Check if this is a known data source attribute by inheritance chain
                var currentType = attributeClass;
                while (currentType != null)
                {
                    var typeName = currentType.Name;
                    
                    // Check for known data source attributes
                    if (typeName == "ArgumentsAttribute")
                    {
                        return true;
                    }
                    
                    // For generic types, check the type name without arity
                    if (currentType.IsGenericType)
                    {
                        var genericTypeName = currentType.OriginalDefinition?.Name ?? typeName;
                        if (genericTypeName.StartsWith("DataSourceGeneratorAttribute", StringComparison.Ordinal) ||
                            genericTypeName.StartsWith("AsyncDataSourceGeneratorAttribute", StringComparison.Ordinal) ||
                            genericTypeName.StartsWith("ClassDataSourceAttribute", StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }
                    
                    // Also check if we have IDataSourceAttribute interface (use AllInterfaces to catch indirect implementations)
                    if (dataSourceInterface != null && 
                        currentType.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, dataSourceInterface)))
                    {
                        return true;
                    }
                    
                    currentType = currentType.BaseType;
                }
                
                return false;
            })
            .ToImmutableArray();

        if (dataAttributes.IsDefaultOrEmpty)
        {
            return;
        }

        var types = GetTypes(parameters, propertySymbol);

        if (!methodDataSourcesOnly)
        {
            CheckPropertyAccessor(context, propertySymbol);
        }

        foreach (var attribute in dataAttributes)
        {
            var isMethodDataSource = SymbolEqualityComparer.Default.Equals(attribute.AttributeClass,
                    context.Compilation.GetTypeByMetadataName(WellKnown.AttributeFullyQualifiedClasses.MethodDataSource.WithoutGlobalPrefix))
                || (attribute.AttributeClass?.IsGenericType is true
                    && SymbolEqualityComparer.Default.Equals(attribute.AttributeClass.OriginalDefinition,
                        context.Compilation.GetTypeByMetadataName(WellKnown.AttributeFullyQualifiedClasses.GenericMethodDataSource.WithoutGlobalPrefix)));

            if (isMethodDataSource ? skipMethodDataSources : methodDataSourcesOnly)
            {
                continue;
            }

            if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass,
                    context.Compilation.GetTypeByMetadataName(WellKnown.AttributeFullyQualifiedClasses.Arguments.WithoutGlobalPrefix)))
            {
                CheckArguments(context, attribute, parameters, propertySymbol);
                continue;
            }

            if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass,
                    context.Compilation.GetTypeByMetadataName(WellKnown.AttributeFullyQualifiedClasses.MethodDataSource.WithoutGlobalPrefix)))
            {
                // For property injection, only validate against the property type, not method parameters
                var typesToValidate = propertySymbol != null
                    ? ImmutableArray.Create(propertySymbol.Type)
                    : parameters.Select(p => p.Type).ToImmutableArray().WithoutCancellationTokenParameter();

                CheckMethodDataSource(context, attribute, testClassType, typesToValidate, propertySymbol, parameters);
                continue;
            }

            if (attribute.AttributeClass?.IsGenericType is true
                && SymbolEqualityComparer.Default.Equals(attribute.AttributeClass.OriginalDefinition,
                    context.Compilation.GetTypeByMetadataName(WellKnown.AttributeFullyQualifiedClasses.GenericMethodDataSource.WithoutGlobalPrefix)))
            {
                // For property injection, only validate against the property type, not method parameters
                var typesToValidate = propertySymbol != null 
                    ? ImmutableArray.Create(propertySymbol.Type)
                    : parameters.Select(p => p.Type).ToImmutableArray().WithoutCancellationTokenParameter();
                CheckMethodDataSource(context, attribute, testClassType, typesToValidate, propertySymbol, parameters);
                continue;
            }
            
            // For all other IDataSourceAttribute implementations, check type arguments
            if (attribute.AttributeClass != null && 
                dataSourceInterface != null &&
                attribute.AttributeClass.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, dataSourceInterface)))
            {
                var typesToValidate = propertySymbol != null 
                    ? ImmutableArray.Create(propertySymbol.Type)
                    : types;
                CheckDataGenerator(context, attribute, typesToValidate);
            }
        }
    }

    private void CheckPropertyAccessor(SymbolAnalysisContext context, IPropertySymbol? propertySymbol)
    {
        if (propertySymbol is null)
        {
            return;
        }

        if (propertySymbol is { IsStatic: false, IsRequired: false })
        {
            // Skip required keyword enforcement if the property is in a class that inherits from System.Attribute
            if (IsInAttributeClass(propertySymbol.ContainingType))
            {
                // Attribute classes don't need to enforce the required keyword for injected properties
            }
            else
            {
                context.ReportDiagnostic(Diagnostic.Create(Rules.PropertyRequiredNotSet, propertySymbol.Locations.FirstOrDefault()));
            }
        }

        if (propertySymbol is { IsStatic: true, SetMethod: null })
        {
            context.ReportDiagnostic(Diagnostic.Create(Rules.MustHavePropertySetter, propertySymbol.Locations.FirstOrDefault()));
        }
    }

    private static bool IsInAttributeClass(INamedTypeSymbol? typeSymbol)
    {
        if (typeSymbol is null)
        {
            return false;
        }

        // Check if the type or any of its base types is System.Attribute
        return typeSymbol.IsOrInherits("global::System.Attribute");
    }

    private ImmutableArray<ITypeSymbol> GetTypes(ImmutableArray<IParameterSymbol> parameters, IPropertySymbol? propertySymbol)
    {
        var types = parameters.Select(x => x.Type).Concat(new[] { propertySymbol?.Type }).Where(t => t != null);

        return types.OfType<ITypeSymbol>().ToImmutableArray().WithoutCancellationTokenParameter();
    }

    private void CheckArguments(SymbolAnalysisContext context, AttributeData argumentsAttribute,
        ImmutableArray<IParameterSymbol> parameters, IPropertySymbol? propertySymbol)
    {
        if (argumentsAttribute.ConstructorArguments.IsDefaultOrEmpty)
        {
            context.ReportDiagnostic(
                Diagnostic.Create(Rules.NoTestDataProvided,
                    argumentsAttribute.GetLocation())
            );
            return;
        }

        var arguments = argumentsAttribute.ConstructorArguments.First().IsNull
            ? ImmutableArray.Create(default(TypedConstant))
            : argumentsAttribute.ConstructorArguments.First().Values;

        var cancellationTokenType = context.Compilation.GetTypeByMetadataName("System.Threading.CancellationToken");

        for (var i = 0; i < Math.Max(parameters.Length, arguments.Length); i++)
        {
            var parameter = parameters.ElementAtOrDefault(i);

            if (parameter is null && propertySymbol is null)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(Rules.TooManyArguments, argumentsAttribute.GetLocation())
                );
                break;
            }

            var argumentExists = i + 1 <= arguments.Length;

            var typeSymbol = parameter?.Type ?? propertySymbol!.Type;

            var argument = arguments.ElementAtOrDefault(i);

            // Handle params parameters specifically
            if (parameter?.IsParams == true && typeSymbol.IsCollectionType(context.Compilation, out var innerType))
            {
                // For params parameters, validate remaining arguments against the element type
                var remainingArguments = arguments.Skip(i);
                if (remainingArguments.All(x => x.IsNull || CanConvert(context, x, innerType)))
                {
                    break;
                }
            }
            // Handle regular collection types (non-params)
            else if (typeSymbol.IsCollectionType(context.Compilation, out innerType)
                && arguments.Skip(i).Select(x => x.Type).All(x => CanConvert(context, x, innerType)))
            {
                break;
            }

            if (SymbolEqualityComparer.Default.Equals(typeSymbol, cancellationTokenType))
            {
                continue;
            }

            if (!argumentExists && parameter?.IsOptional is true)
            {
                continue;
            }

            if (!argumentExists)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(Rules.WrongArgumentTypeTestData,
                        argumentsAttribute.GetLocation(),
                        "<null>",
                        typeSymbol.ToDisplayString())
                );
                return;
            }

            if (argument.IsNull && typeSymbol.NullableAnnotation == NullableAnnotation.NotAnnotated)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(Rules.MethodParameterBadNullability,
                        parameter?.Locations.FirstOrDefault() ?? propertySymbol!.Locations.FirstOrDefault(),
                        parameter?.Name ?? propertySymbol!.Name)
                );
            }

            if (IsEnumAndInteger(typeSymbol, argument.Type))
            {
                continue;
            }

            if (!argument.IsNull && !CanConvert(context, argument, typeSymbol))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(Rules.WrongArgumentTypeTestData,
                        argumentsAttribute.GetLocation(),
                        argument.Type?.ToDisplayString(),
                        typeSymbol.ToDisplayString())
                );
                return;
            }
        }
    }

    private void CheckMethodDataSource(SymbolAnalysisContext context,
        AttributeData attribute,
        INamedTypeSymbol testClassType,
        ImmutableArray<ITypeSymbol> testParameterTypes,
        IPropertySymbol? propertySymbol = null,
        ImmutableArray<IParameterSymbol> parameterSymbols = default)
    {
        {
            // Guard against missing constructor arguments (can happen during compilation errors)
            if (attribute.ConstructorArguments.IsDefaultOrEmpty)
            {
                return;
            }

            var type = attribute.AttributeClass?.IsGenericType == true
                ? attribute.AttributeClass.TypeArguments.First()
                : attribute.ConstructorArguments[0].Value as INamedTypeSymbol ?? testClassType;

            var methodName = attribute.ConstructorArguments[0].Value as string
                         ?? (attribute.ConstructorArguments.Length > 1 ? attribute.ConstructorArguments[1].Value as string : null);

            // If method name couldn't be resolved, skip validation (compilation error will be reported separately)
            if (string.IsNullOrEmpty(methodName))
            {
                return;
            }

            var argumentsNamedArgument = attribute.NamedArguments
                .FirstOrDefault(x => x.Key == "Arguments")
                .Value;

            // Kept as TypedConstants (not just their types) so a null element can be told apart: its Type is the
            // array's element type (object), which would otherwise fail to convert to every parameter type.
            var argumentsForMethodCall =
                argumentsNamedArgument.Kind == TypedConstantKind.Array
                    ? argumentsNamedArgument.Values.ToArray()
                    : Array.Empty<TypedConstant>();

            // Look for methods first
            var methodSymbols = (type as INamedTypeSymbol)?.GetSelfAndBaseTypes()
                .SelectMany(x => x.GetMembers())
                .OfType<IMethodSymbol>()
                .ToArray() ?? Array.Empty<IMethodSymbol>();

            // An overload that takes exactly the Arguments wins over one that also takes an injected trailing
            // CancellationToken, as it does at runtime, whatever order the overloads are declared in.
            // A generic data method is skipped while a non-generic one exists: neither mode can call it without
            // type arguments, so IEnumerable<int> Rows() is used over IEnumerable<T> Rows<T>().
            var dataSourceMethod = methodSymbols
                                               .FirstOrDefault(methodSymbol =>
                                                   methodSymbol.Name == methodName &&
                                                   !methodSymbol.IsGenericMethod &&
                                                   ArgumentsMatchParameterTypes(context, argumentsForMethodCall, methodSymbol.Parameters.Select(p => p.Type)))
                                           ?? methodSymbols
                                               .FirstOrDefault(methodSymbol =>
                                                   methodSymbol.Name == methodName &&
                                                   !methodSymbol.IsGenericMethod &&
                                                   ArgumentsMatchParameterTypes(context, argumentsForMethodCall, methodSymbol.Parameters.WithoutCancellationTokenParameter().Select(p => p.Type)))
                                           ?? FindOptionalDataSource(context, argumentsForMethodCall, methodSymbols, methodName!, type!)
                                           ?? methodSymbols.FirstOrDefault(x => x.Name == methodName && !x.IsGenericMethod)
                                           ?? methodSymbols.FirstOrDefault(x => x.Name == methodName);

            // If no method found, check for properties or fields
            if (dataSourceMethod is null)
            {
                var propertySymbols = (type as INamedTypeSymbol)?.GetSelfAndBaseTypes()
                    .SelectMany(x => x.GetMembers())
                    .Where(x => x is IPropertySymbol or IFieldSymbol)
                    .ToArray() ?? Array.Empty<IPropertySymbol>();

                var dataSourceProperty = propertySymbols.FirstOrDefault(x => x.Name == methodName);

                if (dataSourceProperty is null)
                {
                    context.ReportDiagnostic(
                        Diagnostic.Create(
                            Rules.NoMethodFound,
                            attribute.GetLocation())
                    );
                    return;
                }

                // Properties are valid data sources, no need to check return type for void
                return;
            }

            var ambiguousOverloads = FindAmbiguousOverloads(context.Compilation, type, methodSymbols, methodName!, argumentsNamedArgument);
            if (ambiguousOverloads is not null)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        Rules.AmbiguousMethodDataSourceOverload,
                        attribute.GetLocation(),
                        methodName,
                        string.Join(", ", ambiguousOverloads.Select(m => m.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat))))
                );
                return;
            }

            if (dataSourceMethod.ReturnsVoid)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        Rules.MethodMustReturnData,
                        attribute.GetLocation())
                );
                return;
            }

            if (!dataSourceMethod.IsStatic
                && !dataSourceMethod.ContainingType.InstanceConstructors.Any(c => c.Parameters.IsDefaultOrEmpty)
                && SymbolEqualityComparer.Default.Equals(dataSourceMethod.ContainingType, testClassType))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        Rules.InstanceMethodSource,
                        attribute.GetLocation())
                );
                return;
            }

            // The test class (or a type it derives from) supplies its own instance. Any other provider is created
            // with Activator.CreateInstance in both modes, which needs a public parameterless constructor (#7505).
            var canBeInstanceMethod = (propertySymbol != null || context.Symbol is IMethodSymbol)
                && (IsTestClassOrAncestor(testClassType, type)
                    ? testClassType.InstanceConstructors.Any(c => c.Parameters.IsDefaultOrEmpty)
                    : CanActivateProvider(type));

            if (!canBeInstanceMethod && !dataSourceMethod.IsStatic && attribute.ConstructorArguments.Length != 1)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        Rules.MethodMustBeStatic,
                        attribute.GetLocation())
                );
                return;
            }

            if (dataSourceMethod.DeclaredAccessibility != Accessibility.Public)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        Rules.MethodMustBePublic,
                        attribute.GetLocation())
                );
                return;
            }

            // Special check for property injection - the method should return exactly the property type or Func<PropertyType>
            if (propertySymbol != null)
            {
                var returnType = dataSourceMethod.ReturnType;
                var propertyType = propertySymbol.Type;
                
                // For property injection, if the return type exactly matches the property type, it's valid
                if (returnType.ToDisplayString() == propertyType.ToDisplayString())
                {
                    return; // Valid property injection
                }
                
                // Check if return type is Func<T> where T matches the property type
                if (IsFunc(context.Compilation, returnType, out var funcType))
                {
                    var funcReturnType = funcType.TypeArguments[0];
                    if (funcReturnType.ToDisplayString() == propertyType.ToDisplayString() ||
                        context.Compilation.HasImplicitConversion(funcReturnType, propertyType))
                    {
                        return; // Valid - Func<T> where T matches property type
                    }
                }
                
                // Check if types are compatible with implicit conversion
                var conversion = context.Compilation.ClassifyConversion(returnType, propertyType);
                if (conversion.IsImplicit || conversion.IsIdentity)
                {
                    return; // Valid property injection with implicit conversion
                }
                
                // For property injection, we don't support IEnumerable - properties need single values
                // If the return type is Func<T>, report T instead since that's what will be injected
                var reportedType = returnType;
                if (IsFunc(context.Compilation, returnType, out var funcTypeForError))
                {
                    reportedType = funcTypeForError.TypeArguments[0];
                }
                
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        Rules.WrongArgumentTypeTestData,
                        attribute.GetLocation(),
                        reportedType.ToDisplayString(),
                        propertyType.ToDisplayString())
                );
                return; // Don't continue with further checks - we've already reported the error
            }

            // If we already handled property injection, don't continue
            // This should never happen due to the early return above, but let's be safe
            if (propertySymbol != null)
            {
                return;
            }
            
            var unwrappedTypes = UnwrapTypes(context,
                dataSourceMethod,
                testParameterTypes,
                out var isFunc,
                out var isTuples);
            

            if (!isFunc && unwrappedTypes.Any(x => x.HasVisibleMutability()))
            {
                context.ReportDiagnostic(Diagnostic.Create(Rules.ReturnFunc,
                    dataSourceMethod.Locations.FirstOrDefault()));
            }

            var dataSourceMethodParameterTypes = dataSourceMethod.Parameters
                .WithoutCancellationTokenParameter()
                .Select(x => x.Type)
                .ToArray();

            // Note: We no longer check if test has multiple parameters when data source doesn't return tuples
            // because the data source method can return arrays of arrays (object[][]) to satisfy multiple parameters

            // Skip type checking if unwrappedTypes is empty (indicating object[] which can contain any types)
            if (unwrappedTypes.Length == 0)
            {
                // object[] can contain any types - skip compile-time type checking
                return;
            }

            // A member declared as object, an interface, dynamic, a type parameter or an unsealed class may hold an
            // enumerable or a task at run time, which both modes read as rows (#7178), so its rows are only known then.
            // Generic tests keep the declared-type inference checks below.
            if (unwrappedTypes is [var declaredRow]
                && SymbolEqualityComparer.Default.Equals(declaredRow, dataSourceMethod.ReturnType)
                && CanHoldRuntimeRowShape(declaredRow)
                && !testParameterTypes.Any(ContainsMethodTypeParameter))
            {
                return;
            }
            
            // A scalar row can bind the first parameter while optional test parameters keep
            // their defaults and params tails are empty. Typed tuple rows use their separate
            // whole-tuple binding rules below. Runtime tuple rows must either bind whole
            // to a tuple-compatible parameter or keep their expansion diagnostics.
            if (!isTuples && unwrappedTypes.Length == 1 && testParameterTypes.Length > 1
                && (!IsRuntimeTupleRow(unwrappedTypes[0])
                    || (IsRuntimeTupleRow(testParameterTypes[0], unwrapNullable: false)
                        && context.Compilation.ClassifyCommonConversion(unwrappedTypes[0], testParameterTypes[0])
                            is { IsImplicit: true, IsUserDefined: false }))
                && context.Symbol is IMethodSymbol testMethod
                && testMethod.Parameters.WithoutTestMethodCancellationTokens().Skip(1)
                    .All(p => p.IsOptional || p.HasExplicitDefaultValue || p.IsParams))
            {
                testParameterTypes = testParameterTypes.Take(1).ToImmutableArray();
            }

            // The row shape both execution modes bind (whole or spread, omitted trailing arrays, collected extra values,
            // explicit [GenerateGenericTest] types), with types inferred by the unifier shared with them. When it binds,
            // the older shape checks below must not reject it (#7587, #7622, #7489).
            var rowBinds = propertySymbol is null && !parameterSymbols.IsDefaultOrEmpty
                && MethodRowBinding.GetRowType(context.Compilation, dataSourceMethod.ReturnType) is var declaredRowType
                && MethodRowBinding.Binds(context.Compilation, declaredRowType, MethodRowBinding.GetTupleElements(declaredRowType),
                    parameterSymbols, context.Symbol);

            // A nested type parameter whose certain inference breaks its constraints (#7520).
            // A row another reading binds (whole rather than spread) is not reported.
            if (propertySymbol is null && !parameterSymbols.IsDefaultOrEmpty && !rowBinds
                && MethodRowBinding.GetRowType(context.Compilation, dataSourceMethod.ReturnType) is var constrainedRowType
                && MethodRowBinding.FindNestedConstraintViolation(context.Compilation, constrainedRowType,
                    MethodRowBinding.GetTupleElements(constrainedRowType), parameterSymbols, context.Symbol) is { } violation)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    Rules.WrongArgumentTypeTestData,
                    attribute.GetLocation(),
                    string.Join(", ", unwrappedTypes.Select(t => t?.ToDisplayString(TestDataTypeDisplayFormat) ?? "null")),
                    string.Join(", ", testParameterTypes.Select(t => t?.ToDisplayString(TestDataTypeDisplayFormat) ?? "null")))
                );
                return;
            }


            if (isTuples && unwrappedTypes.Length != testParameterTypes.Length && !rowBinds)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    Rules.WrongArgumentTypeTestData,
                    attribute.GetLocation(),
                    string.Join(", ", unwrappedTypes.Select(t => t?.ToDisplayString(TestDataTypeDisplayFormat) ?? "null")),
                    string.Join(", ", testParameterTypes.Select(t => t?.ToDisplayString(TestDataTypeDisplayFormat) ?? "null")))
                );
                return;
            }
            
            // Include nullable class parameters so repeated occurrences only validate certain inference.
            var inferredTypeArguments = testParameterTypes.Any(t => t is ITypeParameterSymbol
                or INamedTypeSymbol
                {
                    OriginalDefinition.SpecialType: SpecialType.System_Nullable_T,
                    TypeArguments: [ITypeParameterSymbol { DeclaringMethod: null }]
                })
                ? CompilationExtensions.InferTypeArguments(context.Compilation, unwrappedTypes, testParameterTypes)
                : null;

            var wholeTupleWithOmissions = unwrappedTypes.Length == 1
                && CanBindWholeTupleWithOmissions(context, unwrappedTypes[0], testParameterTypes);

            var conversions = unwrappedTypes.ZipAll(wholeTupleWithOmissions ? testParameterTypes.Take(1) : testParameterTypes,
                (argument, parameter) => 
                {
                    // Handle exact type matches for property injection where types might have different metadata
                    if (propertySymbol != null && 
                        argument != null && 
                        parameter != null && 
                        argument.ToDisplayString() == parameter.ToDisplayString())
                    {
                        return true;
                    }
                    // Only a preserved whole row can use runtime tuple reconstruction.
                    return (!isTuples && CanConvertReferenceTuple(argument, parameter, context))
                        || context.Compilation.CanBindToTestParameter(argument, parameter, inferredTypeArguments);
                });

            if (!conversions.All(x => x) && !rowBinds)
            {
                // A broad declared type (object, an interface, int?) that a run-time value could still satisfy:
                // explain that source-generated mode infers the type argument from the declared type (#7116).
                for (var i = 0; i < unwrappedTypes.Length && i < testParameterTypes.Length; i++)
                {
                    if (TryReportDeclaredTypeInference(context, attribute.GetLocation(),
                            unwrappedTypes[i], testParameterTypes[i], inferredTypeArguments))
                    {
                        return;
                    }
                }

                context.ReportDiagnostic(
                    Diagnostic.Create(
                        Rules.WrongArgumentTypeTestData,
                        attribute.GetLocation(),
                        string.Join(", ", unwrappedTypes.Select(t => t?.ToDisplayString(TestDataTypeDisplayFormat) ?? "null")),
                        string.Join(", ", testParameterTypes.Select(t => t?.ToDisplayString(TestDataTypeDisplayFormat) ?? "null")))
                );
                return;
            }

            if (!(argumentsForMethodCall.Length == dataSourceMethod.Parameters.Length
                    ? ArgumentsMatchParameterTypes(context, argumentsForMethodCall, dataSourceMethod.Parameters.Select(p => p.Type))
                    : ScoreOptionalDataSource(context, argumentsForMethodCall, dataSourceMethod) >= 0))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        Rules.WrongArgumentTypeTestData,
                        attribute.GetLocation(),
                        string.Join(", ", argumentsForMethodCall.Select(x => x.IsNull ? "null" : x.Type?.ToString())),
                        string.Join<ITypeSymbol>(", ", dataSourceMethodParameterTypes),
                        "for the `Arguments` array")
                );
                return;
            }

            if (rowBinds)
            {
                return;
            }

            if (wholeTupleWithOmissions || (testParameterTypes.Length == 1
                && unwrappedTypes.Length == 1
                && ((!isTuples && CanConvertReferenceTuple(unwrappedTypes[0], testParameterTypes[0], context))
                    || context.Compilation.CanBindToTestParameter(unwrappedTypes[0], testParameterTypes[0]))))
            {
                return;
            }

            if (unwrappedTypes.Any(x => x.IsGenericDefinition()))
            {
                return;
            }

            if (isTuples)
            {

                if (unwrappedTypes.Length != testParameterTypes.Length)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        Rules.WrongArgumentTypeTestData,
                        attribute.GetLocation(),
                        string.Join(", ", unwrappedTypes.Select(t => t?.ToDisplayString(TestDataTypeDisplayFormat) ?? "null")),
                        string.Join(", ", testParameterTypes.Select(t => t?.ToDisplayString(TestDataTypeDisplayFormat) ?? "null")))
                    );
                    return;
                }

                for (var i = 0; i < testParameterTypes.Length; i++)
                {
                    var parameterType = testParameterTypes.ElementAtOrDefault(i);
                    var argumentType = unwrappedTypes.ElementAtOrDefault(i);

                    if (parameterType?.IsGenericDefinition() == true)
                    {
                        continue;
                    }

                    if (!context.Compilation.HasImplicitConversionOrGenericParameter(argumentType, parameterType))
                    {
                        context.ReportDiagnostic(
                            Diagnostic.Create(
                                Rules.WrongArgumentTypeTestData,
                                attribute.GetLocation(),
                                argumentType,
                                parameterType)
                        );
                        return;
                    }
                }

                return;
            }

            context.ReportDiagnostic(
                Diagnostic.Create(
                    Rules.WrongArgumentTypeTestData,
                    attribute.GetLocation(),
                    string.Join(", ", unwrappedTypes.Select(t => t?.ToDisplayString(TestDataTypeDisplayFormat) ?? "null")),
                    string.Join(", ", testParameterTypes.Select(t => t?.ToDisplayString(TestDataTypeDisplayFormat) ?? "null")))
            );
        }
    }

    // Mirrors TestMetadataGenerator.CanHoldRuntimeRowShape, which routes such members through run-time row reading.
    private static bool CanHoldRuntimeRowShape(ITypeSymbol type)
        => type switch
        {
            ITypeParameterSymbol => true,
            { TypeKind: TypeKind.Interface or TypeKind.Dynamic } => true,
            INamedTypeSymbol { IsGenericType: true, Name: "Tuple", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } => false,
            { TypeKind: TypeKind.Class, IsSealed: false } => true,
            _ => false
        };

    private static bool ContainsMethodTypeParameter(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method } => true,
        IArrayTypeSymbol array => ContainsMethodTypeParameter(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.Any(ContainsMethodTypeParameter),
        _ => false
    };

    private static IMethodSymbol? FindOptionalDataSource(SymbolAnalysisContext context, TypedConstant[] arguments,
        IMethodSymbol[] methods, string name, ITypeSymbol targetType)
    {
        // Inaccessible declarations cannot hide an otherwise available base source.
        var availableMethods = methods.Where(method => method.Name == name && !method.IsGenericMethod
            && (SymbolEqualityComparer.Default.Equals(method.ContainingType, targetType)
                || (method.DeclaredAccessibility != Accessibility.Private
                    && context.Compilation.IsSymbolAccessibleWithin(method, context.Compilation.Assembly))))
            .ToArray();
        IMethodSymbol? best = null;
        var bestScore = -1;
        foreach (var method in availableMethods)
        {
            if (availableMethods.Any(derived => HidesBaseSignature(derived, method)))
            {
                continue;
            }

            var score = ScoreOptionalDataSource(context, arguments, method);
            var moreSpecific = best is not null && score == bestScore && score >= 0
                && IsMoreSpecificOptionalDataSource(context.Compilation, method, best, arguments.Length);
            if (score > bestScore || moreSpecific)
            {
                best = method;
                bestScore = score;
            }
        }

        return best;
    }

    // Specificity compares parameter conversions, including lifted nullable conversions, rather than
    // boxed argument conversions. Mirrors IsMoreSpecificDataSourceOverload and reflection's IsMoreSpecific.
    private static bool IsMoreSpecificOptionalDataSource(Compilation compilation, IMethodSymbol candidate,
        IMethodSymbol other, int argumentCount)
    {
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

    private static bool HidesBaseSignature(IMethodSymbol derived, IMethodSymbol candidate)
    {
        if (derived.Name != candidate.Name || derived.Arity != candidate.Arity
            || derived.Parameters.Length != candidate.Parameters.Length)
        {
            return false;
        }

        var isDerived = derived.ContainingType.BaseType?.GetSelfAndBaseTypes()
            .Any(type => SymbolEqualityComparer.Default.Equals(type, candidate.ContainingType)) == true;
        return isDerived && derived.Parameters.Zip(candidate.Parameters, (left, right) =>
            left.RefKind == right.RefKind && SymbolEqualityComparer.Default.Equals(left.Type, right.Type)).All(equal => equal);
    }

    // Mirrors the invocation conversions accepted by both MethodDataSource execution paths.
    private static bool IsOptionalInvocationConversion(Compilation compilation, ITypeSymbol? argumentType, ITypeSymbol parameterType)
    {
        var conversion = compilation.ClassifyCommonConversion(argumentType!, parameterType);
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

    // Defaults belong to the selected declaration: an override does not inherit its base method's defaults.
    // Supplied arguments bind positionally; only omitted token parameters are injected.
    private static int ScoreOptionalDataSource(SymbolAnalysisContext context, TypedConstant[] arguments, IMethodSymbol method)
    {
        if (arguments.Length > method.Parameters.Length)
        {
            return -1;
        }

        var score = 0;
        for (var i = 0; i < method.Parameters.Length; i++)
        {
            var parameter = method.Parameters[i];
            if (i >= arguments.Length)
            {
                if (!parameter.HasExplicitDefaultValue
                    && parameter.Type.ToDisplayString() != "System.Threading.CancellationToken")
                {
                    return -1;
                }

                continue;
            }

            var argument = arguments[i];
            if (!DataSourceArgumentMatches(context.Compilation, argument, parameter.Type, invocationOnly: true))
            {
                return -1;
            }

            if (!argument.IsNull)
            {
                score += SymbolEqualityComparer.Default.Equals(argument.Type, parameter.Type) ? 2 : 1;
            }
        }

        return score;
    }

    private static bool ArgumentsMatchParameterTypes(SymbolAnalysisContext context, TypedConstant[] argumentsForMethodCall,
        IEnumerable<ITypeSymbol> parameterTypes)
    {
        var parameterTypeArray = parameterTypes as ITypeSymbol[] ?? parameterTypes.ToArray();

        // Checked up front: a missing argument would otherwise reach the comparison below as default(TypedConstant),
        // whose IsNull is true, and pass for any parameter that accepts null.
        if (argumentsForMethodCall.Length != parameterTypeArray.Length)
        {
            return false;
        }

        for (var i = 0; i < argumentsForMethodCall.Length; i++)
        {
            var argument = argumentsForMethodCall[i];
            var matches = DataSourceArgumentMatches(context.Compilation, argument, parameterTypeArray[i], invocationOnly: false);

            if (!matches)
            {
                return false;
            }
        }

        return true;
    }

    // Exact-count matching retains its existing generic/conversion behavior; optional overload selection
    // is restricted to conversions supported by invocation in both execution modes.
    private static bool DataSourceArgumentMatches(Compilation compilation, TypedConstant argument,
        ITypeSymbol parameterType, bool invocationOnly)
    {
        return argument.IsNull
            ? CanAcceptNull(parameterType)
            : invocationOnly
                ? IsOptionalInvocationConversion(compilation, argument.Type, parameterType)
                : compilation.HasImplicitConversionOrGenericParameter(argument.Type, parameterType);
    }

    // Mirrors the null-argument overload selection in both execution modes (added in #7143): a null argument binds to
    // any parameter that can hold null, i.e. anything other than a non-nullable value type.
    private static bool CanAcceptNull(ITypeSymbol parameterType)
    {
        if (parameterType is ITypeParameterSymbol typeParameter)
        {
            // Neither mode infers a generic data source method's type arguments from a null argument.
            return typeParameter.TypeParameterKind != TypeParameterKind.Method
                   && !typeParameter.HasValueTypeConstraint
                   && !typeParameter.HasUnmanagedTypeConstraint;
        }

        return !parameterType.IsValueType
               || parameterType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
    }

    // Nullable value tuples box as their underlying tuple type before runtime row expansion.
    private static bool IsRuntimeTupleRow(ITypeSymbol type, bool unwrapNullable = true)
    {
        if (unwrapNullable && type is INamedTypeSymbol
            {
                OriginalDefinition.SpecialType: SpecialType.System_Nullable_T,
                TypeArguments: [var underlyingType]
            })
        {
            type = underlyingType;
        }

        return type.IsGloballyQualified("global::System.Runtime.CompilerServices.ITuple")
            || type.AllInterfaces.Any(i =>
                i.IsGloballyQualified("global::System.Runtime.CompilerServices.ITuple"));
    }

    // Only a matching tuple row binds whole before omittable parameters. A nested tuple row
    // has a different type and continues to spread, including an explicitly supplied optional.
    private static bool CanBindWholeTupleWithOmissions(SymbolAnalysisContext context, ITypeSymbol rowType,
        ImmutableArray<ITypeSymbol> parameterTypes)
    {
        if (context.Symbol is not IMethodSymbol method || parameterTypes.Length < 2
            || !SymbolEqualityComparer.Default.Equals(rowType, parameterTypes[0])
            || !TryGetTupleElementTypes(rowType, context.Compilation, out _))
        {
            return false;
        }

        // testParameterTypes and this parameter list both exclude engine-injected tokens.
        var cancellationToken = context.Compilation.GetTypeByMetadataName("System.Threading.CancellationToken");
        var dataParameters = method.Parameters
            .Where(parameter => !SymbolEqualityComparer.Default.Equals(parameter.Type, cancellationToken)).ToArray();
        return dataParameters.Skip(1).All(parameter => parameter.IsOptional || parameter.IsParams
            || SymbolEqualityComparer.Default.Equals(parameter, dataParameters[^1])
            && parameter.Type is IArrayTypeSymbol { IsSZArray: true });
    }

    private ImmutableArray<ITypeSymbol> UnwrapTypes(SymbolAnalysisContext context,
        IMethodSymbol methodContainingTestData,
        ImmutableArray<ITypeSymbol> testParameterTypes,
        out bool isFunc,
        out bool isTuples)
    {
        isFunc = false;
        isTuples = false;

        var type = methodContainingTestData.ReturnType;

        if (testParameterTypes.Length == 1
            && context.Compilation.HasImplicitConversionOrGenericParameter(type, testParameterTypes[0]))
        {
            return ImmutableArray.Create(type);
        }

        if (context.Symbol is IPropertySymbol)
        {
            // For property injection, we expect a single value, not a collection
            // Only unwrap Func<T> if present, NOT IEnumerable
            if (type is INamedTypeSymbol { IsGenericType: true } propertyFuncType
                && SymbolEqualityComparer.Default.Equals(
                    context.Compilation.GetTypeByMetadataName("System.Func`1"),
                    propertyFuncType.OriginalDefinition))
            {
                isFunc = true;
                type = propertyFuncType.TypeArguments[0];
            }

            return ImmutableArray.Create(type);
        }

        if (methodContainingTestData.ReturnType is not INamedTypeSymbol and not IArrayTypeSymbol)
        {
            return ImmutableArray.Create(methodContainingTestData.ReturnType);
        }

        // Check for Task<T> or ValueTask<T> wrappers first
        if (methodContainingTestData.ReturnType is INamedTypeSymbol { IsGenericType: true } taskType)
        {
            var taskTypeSymbol = context.Compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
            var valueTaskTypeSymbol = context.Compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask`1");

            if ((taskTypeSymbol != null && SymbolEqualityComparer.Default.Equals(taskType.OriginalDefinition, taskTypeSymbol)) ||
                (valueTaskTypeSymbol != null && SymbolEqualityComparer.Default.Equals(taskType.OriginalDefinition, valueTaskTypeSymbol)))
            {
                type = taskType.TypeArguments[0];
            }
        }

        if (type.IsIEnumerable(context.Compilation, out var enumerableInnerType))
        {
            type = enumerableInnerType;
        }

        // Check for IAsyncEnumerable<T>
        if (SymbolEqualityComparer.Default.Equals(type, methodContainingTestData.ReturnType) && IsIAsyncEnumerable(type, context.Compilation, out var asyncEnumerableInnerType))
        {
            type = asyncEnumerableInnerType;
        }

        if (testParameterTypes.Length == 1
            && context.Compilation.HasImplicitConversionOrGenericParameter(type, testParameterTypes[0]))
        {
            return ImmutableArray.Create(type);
        }

        // Peel only the layers the runtime row reader removes: DataSourceHelpers.ToObjectArray invokes
        // one outer Func<T>, then TestDataRowUnwrapper.UnwrapArray strips one TestDataRow<T> and invokes
        // one Func<T> inside it. So Func<T>, TestDataRow<T>, Func<TestDataRow<T>>, TestDataRow<Func<T>>
        // and Func<TestDataRow<Func<T>>> reduce to T, but anything nested deeper (e.g. Func<Func<T>>)
        // reaches the test as a wrapper value and must be checked as such.
        var testDataRowTypeSymbol = context.Compilation.GetTypeByMetadataName("TUnit.Core.TestDataRow`1");

        if (TryUnwrapFunc(context.Compilation, type, out var funcResult))
        {
            isFunc = true;
            type = funcResult;
        }

        if (testDataRowTypeSymbol != null
            && type is INamedTypeSymbol { IsGenericType: true } testDataRowType
            && SymbolEqualityComparer.Default.Equals(testDataRowType.OriginalDefinition, testDataRowTypeSymbol))
        {
            type = testDataRowType.TypeArguments[0];

            if (TryUnwrapFunc(context.Compilation, type, out var rowFuncResult))
            {
                isFunc = true;
                type = rowFuncResult;
            }
        }

        // Decide whole-row binding before marking the row as spread. A nested tuple Item
        // is not reconstructed: CanConvertReferenceTuple checks only the outer row here.
        if (TryGetTupleElementTypes(type, context.Compilation, out var tupleElements))
        {
            if (CanBindWholeTupleWithOmissions(context, type, testParameterTypes)
                || (testParameterTypes.Length == 1
                && (SymbolEqualityComparer.Default.Equals(type, testParameterTypes[0])
                    || CanConvertReferenceTuple(type, testParameterTypes[0], context))))
            {
                return ImmutableArray.Create(type);
            }

            isTuples = true;
            return tupleElements;
        }

        if (testParameterTypes.Length == 1
            && context.Compilation.HasImplicitConversionOrGenericParameter(type, testParameterTypes[0]))
        {
            return ImmutableArray.Create(type);
        }

        // Handle array cases - when a data source returns IEnumerable<T[]> or IAsyncEnumerable<T[]>,
        // each array contains the arguments for one test invocation
        if (type is IArrayTypeSymbol arrayType)
        {
            // Arrays from data sources are always meant to contain test arguments,
            // not to be passed as a single array parameter.
            // Skip compile-time type checking for all array types.
            return ImmutableArray<ITypeSymbol>.Empty;
        }

        return ImmutableArray.Create(type);
    }

    private static bool CanConvertReferenceTuple(ITypeSymbol? source, ITypeSymbol? target,
        SymbolAnalysisContext context)
    {
        // Only test-method invocation reconstructs reference tuples. Constructor binding uses
        // CastHelper directly and must retain the diagnostic for differing tuple types.
        if (context.Symbol is not IMethodSymbol)
        {
            return false;
        }

        var compilation = context.Compilation;

        // Reference tuples have no language-level element conversions. The runtime reconstructs
        // them, so validate the logical elements, including the recursively flattened Rest.
        // Nested reference-tuple Items still use CastHelper rather than reconstruction.
        if (source is not INamedTypeSymbol sourceTuple
            || target is not INamedTypeSymbol targetTuple
            || !IsReferenceTuple(sourceTuple)
            || !IsReferenceTuple(targetTuple)
            || !TryGetTupleElementTypes(source, compilation, out var sourceElements)
            || !TryGetTupleElementTypes(target, compilation, out var targetElements)
            || sourceElements.Length != targetElements.Length)
        {
            return false;
        }

        for (var i = 0; i < sourceElements.Length; i++)
        {
            if (!CanConvertReferenceTupleElement(sourceElements[i], targetElements[i], compilation))
            {
                return false;
            }
        }

        return true;
    }

    private static bool CanConvertReferenceTupleElement(ITypeSymbol source, ITypeSymbol target,
        Compilation compilation)
    {
        var conversion = compilation.ClassifyConversion(source, target);
        if (!conversion.IsImplicit)
        {
            return false;
        }

        // CastHelper unwraps nullable targets, but cannot reconstruct their tuple elements.
        var unwrappedSource = source is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableSource
            ? nullableSource.TypeArguments[0] : source;
        var unwrappedTarget = target is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableTarget
            ? nullableTarget.TypeArguments[0] : target;
        // CastHelper uses Convert.ChangeType for primitive targets, which rejects boxed
        // char values for float/double (including nullable targets).
        if (unwrappedSource.SpecialType == SpecialType.System_Char
            && unwrappedTarget.SpecialType is SpecialType.System_Single or SpecialType.System_Double)
        {
            return false;
        }

        // Boxed native integers are not IConvertible and have no float/double/decimal operators.
        // CastHelper therefore cannot execute these implicit C# numeric conversions.
        if (unwrappedSource.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr
            && unwrappedTarget.SpecialType is SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal)
        {
            return false;
        }

        // Convert.ChangeType cannot produce native integers, and their operators require
        // exact int/long or uint/ulong inputs rather than widening smaller integers first.
        if (unwrappedTarget.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr
            && unwrappedSource.SpecialType is SpecialType.System_Byte or SpecialType.System_SByte
                or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Char)
        {
            return false;
        }

        if (!SymbolEqualityComparer.Default.Equals(target, unwrappedTarget)
            && !conversion.IsUserDefined
            && unwrappedTarget is INamedTypeSymbol { IsTupleType: true }
            && !SymbolEqualityComparer.Default.Equals(unwrappedSource, unwrappedTarget))
        {
            return false;
        }

        // CastHelper and AOT registrations invoke exact operator pairs, without composing
        // standard conversions before or after the user-defined operator.
        if (conversion.IsUserDefined && conversion.MethodSymbol is { } method
            && (!SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, unwrappedSource)
                || !SymbolEqualityComparer.Default.Equals(method.ReturnType, unwrappedTarget)))
        {
            return false;
        }

        // Generated binding recursively reconstructs non-nullable value-tuple Items.
        if (source is INamedTypeSymbol { IsTupleType: true } sourceTuple
            && target is INamedTypeSymbol { IsTupleType: true } targetTuple)
        {
            for (var i = 0; i < sourceTuple.TupleElements.Length; i++)
            {
                if (!CanConvertReferenceTupleElement(sourceTuple.TupleElements[i].Type,
                        targetTuple.TupleElements[i].Type, compilation))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsReferenceTuple(INamedTypeSymbol type)
        => type.Arity is >= 1 and <= 8
            && type.OriginalDefinition is { Name: "Tuple", ContainingType: null } definition
            && definition.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true };

    private static bool TryGetTupleElementTypes(ITypeSymbol type, Compilation compilation,
        out ImmutableArray<ITypeSymbol> elements)
    {
        if (type is INamedTypeSymbol { IsTupleType: true } valueTuple)
        {
            elements = ImmutableArray.CreateRange(valueTuple.TupleElements.Select(e => e.Type));
            return true;
        }

        if (type is INamedTypeSymbol tuple && IsReferenceTuple(tuple))
        {
            // ITuple exposes Rest's elements as part of the same row for arities above seven.
            if (tuple.Arity == 8)
            {
                if (TryGetTupleElementTypes(tuple.TypeArguments[7], compilation, out var rest))
                {
                    elements = ImmutableArray.CreateRange(tuple.TypeArguments.Take(7)).AddRange(rest);
                    return true;
                }
            }
            else
            {
                elements = tuple.TypeArguments;
                return true;
            }
        }

        elements = default;
        return false;
    }

    private void CheckDataGenerator(SymbolAnalysisContext context,
        AttributeData attribute,
        ImmutableArray<ITypeSymbol> testDataTypes)
    {
        var selfAndBaseTypes = attribute.AttributeClass?.GetSelfAndBaseTypes() ?? new List<INamedTypeSymbol>
        {
        }.AsReadOnly();

        var baseGeneratorAttribute = selfAndBaseTypes
            .FirstOrDefault(x => x.AllInterfaces.Any(i => i.IsGloballyQualified(WellKnown.AttributeFullyQualifiedClasses.IDataSourceAttribute.WithGlobalPrefix)));

        // If interface check fails, use name-based detection as fallback
        if (baseGeneratorAttribute is null)
        {
            // Check if this is a known data source generator by name
            var isDataSourceGenerator = selfAndBaseTypes.Any(type =>
            {
                var typeName = type.Name;
                if (type.IsGenericType)
                {
                    var genericTypeName = type.OriginalDefinition?.Name ?? typeName;
                    return genericTypeName.StartsWith("DataSourceGeneratorAttribute", StringComparison.Ordinal) ||
                           genericTypeName.StartsWith("AsyncDataSourceGeneratorAttribute", StringComparison.Ordinal) ||
                           genericTypeName.StartsWith("ClassDataSourceAttribute", StringComparison.Ordinal);
                }
                return typeName == "ArgumentsAttribute";
            });
            
            if (!isDataSourceGenerator)
            {
                return;
            }
        }

        // Get type arguments from the attribute or its base types
        var typeArguments = ImmutableArray<ITypeSymbol>.Empty;
        
        // First, try the same approach as the source generator: look for ITypedDataSourceAttribute<T> interface
        var typedInterface = attribute.AttributeClass?.AllInterfaces
            .FirstOrDefault(i => i.IsGenericType && 
                i.ConstructedFrom.IsGloballyQualifiedNonGeneric(WellKnown.AttributeFullyQualifiedClasses.ITypedDataSourceAttribute.WithGlobalPrefix));
                
        if (typedInterface != null)
        {
            // If the type is a tuple, extract its elements
            if (typedInterface.TypeArguments is
                [
                    INamedTypeSymbol { IsTupleType: true } tupleType
                ])
            {
                typeArguments = ImmutableArray.CreateRange(tupleType.TupleElements.Select(x => x.Type));
            }
            else
            {
                typeArguments = typedInterface.TypeArguments;
            }
        }
        else
        {
            // Fallback: Look specifically for DataSourceGeneratorAttribute or AsyncDataSourceGeneratorAttribute base types
            // which contain the actual data type arguments, not the custom attribute's type parameters
            foreach (var baseType in selfAndBaseTypes)
            {
                if (baseType.IsGenericType && !baseType.TypeArguments.IsEmpty)
                {
                    var originalDef = baseType.OriginalDefinition;
                    var metadataName = originalDef?.ToDisplayString();
                    
                    if (metadataName?.Contains("DataSourceGeneratorAttribute") == true ||
                        metadataName?.Contains("AsyncDataSourceGeneratorAttribute") == true)
                    {
                        typeArguments = baseType.TypeArguments;
                        break;
                    }
                }
            }
            
            // Don't fall back to the attribute's own type arguments - for custom generic attributes
            // implementing IDataSourceAttribute, the generic parameters may not correspond to the
            // test parameter types (they could be used for other purposes in the implementation)
        }

        // A class row infers the class's type arguments from its declared types, as both execution modes infer them,
        // so the constructor parameter types are checked closed over that inference: [Arguments<string[]>] on
        // C<T>(T[] values) infers T as string and matches (#7223).
        if (context.Symbol is INamedTypeSymbol { IsGenericType: true } classSymbol
            && typeArguments.Length == testDataTypes.Length
            && TryCloseOverInferredClassTypeArguments(context.Compilation, classSymbol, typeArguments, testDataTypes) is { } closedTestDataTypes)
        {
            testDataTypes = closedTestDataTypes;
        }

        // Match parameters after closing the method over the same row inference as discovery.
        // Open arrays and generic interfaces must be checked with the inferred type arguments.
        if (context.Symbol is IMethodSymbol { IsGenericMethod: true } method
            && testDataTypes.Any(t => t is IArrayTypeSymbol or INamedTypeSymbol && ReferencesMethodTypeParameter(t))
            && TypedDataSourceInference.InferMethodTypeArguments(attribute.AttributeClass, method) is { } inferred)
        {
            // A typed row can wrap a function or TestDataRow whose tuple spreads into arguments.
            // Generator-base sources retain their existing declared-type argument semantics.
            var hasGeneratorBase = selfAndBaseTypes.Any(TypedDataSourceInference.IsTypedDataSourceBase);
            if (!hasGeneratorBase && typedInterface?.TypeArguments is [var rowType]
                && TypedDataSourceInference.GetRowArgumentTypes(rowType) is { } rowArguments)
            {
                typeArguments = rowArguments;
            }

            // Check constraints while the original method type parameters are still available.
            CheckInferredTypeArgumentConstraints(context, attribute, typeArguments, testDataTypes);

            testDataTypes = TypedRowParameterBinding.GetExpectedTypes(context.Compilation, method,
                method.Construct(inferred), typeArguments);
        }

        if (testDataTypes.Any(x => x.IsGenericDefinition()))
        {
            // Open parameter types are not checked for conversions, but a bare method type parameter is inferred
            // from the typed source's declared type, so its constraints can still be checked (#7116).
            if (!typeArguments.IsEmpty && typeArguments.Length == testDataTypes.Length)
            {
                CheckInferredTypeArgumentConstraints(context, attribute, typeArguments, testDataTypes);
            }

            return;
        }

        // If no type arguments found (like ArgumentsAttribute which returns object?[]?, or custom
        // generic data source attributes), skip compile-time type checking as it will be validated at runtime
        if (typeArguments.IsEmpty)
        {
            return;
        }

        // Check if there's a mismatch in the number of types
        if (typeArguments.Length != testDataTypes.Length)
        {
            // If testDataTypes is empty, show "<none>" instead of empty string
            var testTypesDisplay = testDataTypes.Length == 0 ? "" : string.Join(", ", testDataTypes);
            context.ReportDiagnostic(Diagnostic.Create(Rules.WrongArgumentTypeTestData,
                    attribute.GetLocation() ?? context.Symbol.Locations.FirstOrDefault(),
                    string.Join(", ", typeArguments), testTypesDisplay));
            return;
        }

        var conversions = typeArguments.ZipAll(testDataTypes,
            (returnType, parameterType) => context.Compilation.HasImplicitConversionOrGenericParameter(returnType, parameterType));

        if (conversions.All(x => x))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rules.WrongArgumentTypeTestData,
                attribute.GetLocation() ?? context.Symbol.Locations.FirstOrDefault(),
                string.Join(", ", typeArguments), string.Join(", ", testDataTypes)));
    }

    /// <summary>
    /// The constructor parameter types with the class's type parameters replaced by the types a class row infers for
    /// them, matching each declared type against its parameter type (T takes the declared type, T[] its element type,
    /// List&lt;T&gt; its type argument). Null when the parameter types mention no class type parameter, or when the
    /// row leaves one uninferred or infers it inconsistently; the open types are then checked as before.
    /// </summary>
    private static ImmutableArray<ITypeSymbol>? TryCloseOverInferredClassTypeArguments(Compilation compilation,
        INamedTypeSymbol classSymbol,
        ImmutableArray<ITypeSymbol> declaredTypes,
        ImmutableArray<ITypeSymbol> parameterTypes)
    {
        var classTypeParameters = classSymbol.TypeParameters;
        if (!parameterTypes.Any(t => MentionsAnyTypeParameter(t, classTypeParameters)))
        {
            return null;
        }

        var inferred = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        for (var i = 0; i < parameterTypes.Length; i++)
        {
            if (!TryMatchTypeParameters(parameterTypes[i], declaredTypes[i], classTypeParameters, inferred))
            {
                return null;
            }
        }

        var closed = ImmutableArray.CreateBuilder<ITypeSymbol>(parameterTypes.Length);
        foreach (var parameterType in parameterTypes)
        {
            if (Substitute(compilation, parameterType, inferred) is not { } closedType)
            {
                return null;
            }

            closed.Add(closedType);
        }

        return closed.MoveToImmutable();
    }

    private static bool MentionsAnyTypeParameter(ITypeSymbol type, ImmutableArray<ITypeParameterSymbol> typeParameters) => type switch
    {
        ITypeParameterSymbol typeParameter => typeParameters.Contains(typeParameter, SymbolEqualityComparer.Default),
        IArrayTypeSymbol array => MentionsAnyTypeParameter(array.ElementType, typeParameters),
        INamedTypeSymbol named => named.TypeArguments.Any(t => MentionsAnyTypeParameter(t, typeParameters))
                                  || named.ContainingType is { } containingType && MentionsAnyTypeParameter(containingType, typeParameters),
        _ => false
    };

    // Records what each of the class's type parameters in parameterType takes when a value of declaredType binds to
    // it. False when declaredType does not have parameterType's shape or contradicts an earlier inference.
    private static bool TryMatchTypeParameters(ITypeSymbol parameterType, ITypeSymbol declaredType,
        ImmutableArray<ITypeParameterSymbol> typeParameters, Dictionary<ITypeParameterSymbol, ITypeSymbol> inferred)
    {
        if (!MentionsAnyTypeParameter(parameterType, typeParameters))
        {
            return true;
        }

        switch (parameterType)
        {
            case ITypeParameterSymbol typeParameter:
                if (inferred.TryGetValue(typeParameter, out var existing))
                {
                    return SymbolEqualityComparer.Default.Equals(existing, declaredType);
                }

                inferred[typeParameter] = declaredType;
                return true;
            case IArrayTypeSymbol parameterArray:
                return declaredType is IArrayTypeSymbol declaredArray
                       && declaredArray.Rank == parameterArray.Rank
                       && TryMatchTypeParameters(parameterArray.ElementType, declaredArray.ElementType, typeParameters, inferred);
            case INamedTypeSymbol parameterNamed:
                if (declaredType is not INamedTypeSymbol { IsGenericType: true } declaredNamed
                    || !SymbolEqualityComparer.Default.Equals(parameterNamed.OriginalDefinition, declaredNamed.OriginalDefinition))
                {
                    return false;
                }

                for (var i = 0; i < parameterNamed.TypeArguments.Length; i++)
                {
                    if (!TryMatchTypeParameters(parameterNamed.TypeArguments[i], declaredNamed.TypeArguments[i], typeParameters, inferred))
                    {
                        return false;
                    }
                }

                // Outer<T>.Inner<U> mentions T through its containing type
                return parameterNamed.ContainingType is not { } parameterContaining
                       || declaredNamed.ContainingType is not { } declaredContaining
                       || TryMatchTypeParameters(parameterContaining, declaredContaining, typeParameters, inferred);
            default:
                return false;
        }
    }

    private static ITypeSymbol? Substitute(Compilation compilation, ITypeSymbol type, Dictionary<ITypeParameterSymbol, ITypeSymbol> inferred)
    {
        switch (type)
        {
            case ITypeParameterSymbol typeParameter:
                return inferred.TryGetValue(typeParameter, out var typeArgument) ? typeArgument : type;
            case IArrayTypeSymbol array:
                return Substitute(compilation, array.ElementType, inferred) is { } elementType
                    ? compilation.CreateArrayTypeSymbol(elementType, array.Rank)
                    : null;
            case INamedTypeSymbol named:
                // A type that mentions no inferred type parameter is kept whole, including a nested type such as
                // Outer<int>.Inner<string>, whose containing type's arguments OriginalDefinition would drop
                if (!MentionsAnyTypeParameter(named, inferred.Keys.ToImmutableArray()))
                {
                    return type;
                }

                var definition = named.OriginalDefinition;
                if (named.ContainingType is { } containingType)
                {
                    if (Substitute(compilation, containingType, inferred) is not INamedTypeSymbol substitutedContaining
                        || substitutedContaining.GetTypeMembers(named.Name, named.Arity).FirstOrDefault() is not { } member)
                    {
                        return null;
                    }

                    definition = member;
                }

                if (named.Arity == 0)
                {
                    return definition;
                }

                var typeArguments = new ITypeSymbol[named.TypeArguments.Length];
                for (var i = 0; i < typeArguments.Length; i++)
                {
                    if (Substitute(compilation, named.TypeArguments[i], inferred) is not { } substituted)
                    {
                        return null;
                    }

                    typeArguments[i] = substituted;
                }

                return definition.Construct(typeArguments);
            default:
                return type;
        }
    }

    private static void CheckInferredTypeArgumentConstraints(SymbolAnalysisContext context,
        AttributeData attribute,
        ImmutableArray<ITypeSymbol> typeArguments,
        ImmutableArray<ITypeSymbol> testDataTypes)
    {
        var method = testDataTypes.OfType<ITypeParameterSymbol>()
            .Select(t => t.DeclaringMethod)
            .FirstOrDefault(m => m is not null);
        if (method is null)
        {
            return;
        }

        // Use the type arguments both execution modes actually infer from the typed source, not the
        // positional match against the test parameters: a single type parameter takes the source's first
        // type argument wherever it appears in the signature.
        // Null means the source's type arguments do not map onto the method's, so neither mode infers an instantiation from
        // it and there is no inferred type argument whose constraints could fail: nothing to report here.
        var engineTypeArguments = TypedDataSourceInference.InferMethodTypeArguments(attribute.AttributeClass, method);
        if (engineTypeArguments is null)
        {
            return;
        }

        var inferredTypeArguments = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        for (var i = 0; i < method.TypeParameters.Length; i++)
        {
            inferredTypeArguments[method.TypeParameters[i]] = engineTypeArguments[i];
        }

        for (var i = 0; i < method.TypeParameters.Length; i++)
        {
            // Only the broad declared-type case is reported. A typed source whose exact type breaks the
            // constraints was never flagged here and still fails at run time with the constraint message.
            if (TryReportDeclaredTypeInference(context,
                    attribute.GetLocation() ?? context.Symbol.Locations.FirstOrDefault(),
                    engineTypeArguments[i], method.TypeParameters[i], inferredTypeArguments))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Reports the declared-type TUnit0001 descriptor when <paramref name="argument"/> is a broad declared type
    /// (inferred for a method type parameter) that cannot bind to <paramref name="parameter"/> (#7116).
    /// Shared by the <c>[MethodDataSource]</c> and typed data source checks so both report the same case.
    /// </summary>
    /// <returns><see langword="true"/> when the diagnostic was reported.</returns>
    private static bool TryReportDeclaredTypeInference(SymbolAnalysisContext context,
        Location? location,
        ITypeSymbol? argument,
        ITypeSymbol? parameter,
        IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? inferredTypeArguments)
    {
        if (!CompilationExtensions.IsBroadDeclaredTypeArgument(argument, parameter)
            || context.Compilation.CanBindToTestParameter(argument, parameter, inferredTypeArguments))
        {
            return false;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rules.GenericTypeArgumentInferredFromDeclaredType,
            location,
            parameter!.Name,
            argument!.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
        return true;
    }

    private static bool CanConvert(SymbolAnalysisContext context, TypedConstant argument, ITypeSymbol? methodParameterType)
    {
        if (methodParameterType?.SpecialType == SpecialType.System_Decimal &&
            argument.Type?.SpecialType == SpecialType.System_Double &&
            decimal.TryParse(Convert.ToString(argument.Value, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out _))
        {
            // Decimals can't technically be used in attributes, but we can still write it as a double
            // e.g. [Arguments(1.55)]
            return true;
        }

        if (methodParameterType?.SpecialType == SpecialType.System_Decimal &&
            argument.Type?.SpecialType == SpecialType.System_String &&
            argument.Value is string strValue)
        {
            // For string-to-decimal conversions in attributes, be permissive at compile time
            // The runtime will handle culture-specific parsing with proper fallback
            // Try both dot and comma as decimal separators since these are the most common
            var normalizedValue = strValue.Replace(',', '.');
            if (decimal.TryParse(normalizedValue, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out _))
            {
                // Allow string literals for decimal parameters
                // e.g. [Arguments("123.456")] or [Arguments("123,456")]
                return true;
            }
        }

        if (argument.Type?.SpecialType == SpecialType.System_String &&
            argument.Value is string &&
            (methodParameterType.IsParsableFromString()
             || methodParameterType.TryGetStringTypeConverter(context.Compilation, out _, out _)))
        {
            return true;
        }

        return CanConvert(context, argument.Type, methodParameterType);
    }

    private static bool CanConvert(SymbolAnalysisContext context, ITypeSymbol? argumentType, ITypeSymbol? methodParameterType)
    {
        if (methodParameterType is ITypeParameterSymbol)
        {
            return true;
        }

        if (argumentType is not null
            && methodParameterType is not null
            && context.Compilation.ClassifyConversion(argumentType, methodParameterType)
                is { IsImplicit: true }
                or { IsExplicit: true }
                or { IsNumeric: true })
        {
            return true;
        }

        return context.Compilation.HasImplicitConversionOrGenericParameter(argumentType, methodParameterType);
    }

    private bool IsEnumAndInteger(ITypeSymbol? type1, ITypeSymbol? type2)
    {
        if (type1?.SpecialType is SpecialType.System_Int16 or SpecialType.System_Int32 or SpecialType.System_Int64)
        {
            return type2?.TypeKind == TypeKind.Enum;
        }

        if (type2?.SpecialType is SpecialType.System_Int16 or SpecialType.System_Int32 or SpecialType.System_Int64)
        {
            return type1?.TypeKind == TypeKind.Enum;
        }

        return false;
    }

    private static bool IsTestClassOrAncestor(INamedTypeSymbol testClassType, ITypeSymbol? providerType)
    {
        if (providerType is null)
        {
            return true;
        }

        var provider = providerType.OriginalDefinition;

        return testClassType.GetSelfAndBaseTypes()
                   .Any(t => SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, provider))
               || testClassType.AllInterfaces
                   .Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, provider));
    }

    private static bool CanActivateProvider(ITypeSymbol? providerType)
    {
        if (providerType is null || providerType.IsValueType)
        {
            return true;
        }

        return providerType is INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false } namedType
               && namedType.InstanceConstructors.Any(c => c.Parameters.IsDefaultOrEmpty
                                                         && c.DeclaredAccessibility == Accessibility.Public);
    }

    private static bool IsFunc(Compilation compilation, ITypeSymbol type, [NotNullWhen(true)] out INamedTypeSymbol? funcType)
    {
        if (type is INamedTypeSymbol { IsGenericType: true } namedType
            && SymbolEqualityComparer.Default.Equals(namedType.OriginalDefinition, TUnitSymbols.For(compilation).FuncOfT))
        {
            funcType = namedType;
            return true;
        }

        funcType = null;
        return false;
    }

    private static bool TryUnwrapFunc(Compilation compilation, ITypeSymbol type, [NotNullWhen(true)] out ITypeSymbol? innerType)
    {
        if (IsFunc(compilation, type, out var genericType))
        {
            innerType = genericType.TypeArguments[0];
            return true;
        }

        innerType = null;
        return false;
    }

    private static bool IsIAsyncEnumerable(ITypeSymbol type, Compilation compilation, [NotNullWhen(true)] out ITypeSymbol? innerType)
    {
        innerType = null;

        // Get IAsyncEnumerable<T> type
        var asyncEnumerableType = compilation.GetTypeByMetadataName("System.Collections.Generic.IAsyncEnumerable`1");
        if (asyncEnumerableType == null)
        {
            return false;
        }

        // Check if the type itself is IAsyncEnumerable<T>
        if (type is INamedTypeSymbol namedType && namedType.OriginalDefinition.Equals(asyncEnumerableType, SymbolEqualityComparer.Default))
        {
            innerType = namedType.TypeArguments[0];
            return true;
        }

        // Check interfaces
        var asyncEnumerableInterface = type.AllInterfaces
            .FirstOrDefault(i => i.OriginalDefinition.Equals(asyncEnumerableType, SymbolEqualityComparer.Default));

        if (asyncEnumerableInterface != null)
        {
            innerType = asyncEnumerableInterface.TypeArguments[0];
            return true;
        }

        return false;
    }

    // Reflection mode picks the data source overload with Type.GetMethod(name, flags, binder: null, argumentTypes, modifiers: null),
    // so this mirrors the default binder: only overloads with exactly one parameter per argument are candidates, and
    // when none of them is at least as specific as all the others, the binder throws AmbiguousMatchException.
    // Source-gen mode would silently pick one of them instead, so report the ambiguity at compile time.
    // Returns the tied overloads, or null when the Arguments select a single overload (or cannot be checked).
    private static List<IMethodSymbol>? FindAmbiguousOverloads(Compilation compilation,
        ITypeSymbol targetType,
        IMethodSymbol[] methodSymbols,
        string methodName,
        TypedConstant argumentsNamedArgument)
    {
        ITypeSymbol[] argumentTypes;
        if (argumentsNamedArgument.Kind == TypedConstantKind.Array)
        {
            // A null argument has no runtime type, so reflection mode falls back to a name-only lookup.
            if (argumentsNamedArgument.Values.Any(x => x.IsNull || x.Type is null))
            {
                return null;
            }

            argumentTypes = argumentsNamedArgument.Values.Select(x => x.Type!).ToArray();
        }
        else
        {
            argumentTypes = Array.Empty<ITypeSymbol>();
        }

        var candidates = new List<IMethodSymbol>();
        foreach (var method in methodSymbols)
        {
            // An override is the same runtime method as the member it overrides, which is also in the list.
            if (method.Name != methodName
                || method.Parameters.Length != argumentTypes.Length
                || method.IsOverride)
            {
                continue;
            }

            // Reflection never returns private members inherited from a base type, even with FlattenHierarchy.
            if (method.DeclaredAccessibility == Accessibility.Private
                && !SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, targetType.OriginalDefinition))
            {
                continue;
            }

            // A ref, in or out parameter has a by-ref runtime type (T&), which never matches the argument's type.
            if (method.Parameters.Any(p => p.RefKind != RefKind.None))
            {
                continue;
            }

            // The binder does not infer type arguments: a parameter typed by a method type parameter never matches,
            // while a generic method whose parameters do not use its type parameters competes like any other overload.
            if (method.IsGenericMethod && method.Parameters.Any(p => ReferencesMethodTypeParameter(p.Type)))
            {
                continue;
            }

            var applicable = true;
            for (var i = 0; i < argumentTypes.Length; i++)
            {
                if (!IsBinderConversion(compilation, argumentTypes[i], method.Parameters[i].Type))
                {
                    applicable = false;
                    break;
                }
            }

            if (applicable)
            {
                candidates.Add(method);
            }
        }

        if (candidates.Count < 2)
        {
            return null;
        }

        foreach (var candidate in candidates)
        {
            if (candidates.All(other => ReferenceEquals(candidate, other) || IsAtLeastAsSpecific(compilation, candidate, other, argumentTypes)))
            {
                return null;
            }
        }

        return candidates;
    }

    // Mirrors DefaultBinder.FindMostSpecificMethod: an overload wins when it is more specific for at least one
    // parameter and less specific for none. Overloads with the same parameter types (a member hidden with `new`)
    // are resolved by the binder in favour of the most derived declaration, so they never tie.
    private static bool IsAtLeastAsSpecific(Compilation compilation, IMethodSymbol candidate, IMethodSymbol other, ITypeSymbol?[] argumentTypes)
    {
        var otherWins = false;

        for (var i = 0; i < argumentTypes.Length; i++)
        {
            var candidateType = candidate.Parameters[i].Type;
            var otherType = other.Parameters[i].Type;

            if (SymbolEqualityComparer.Default.Equals(candidateType, otherType))
            {
                continue;
            }

            switch (FindMostSpecificType(compilation, candidateType, otherType, argumentTypes[i]))
            {
                case 1:
                    break;
                case 2:
                    otherWins = true;
                    break;
                default:
                    return false;
            }
        }

        return !otherWins;
    }

    // Mirrors DefaultBinder.FindMostSpecificType: 1 when the first type is more specific, 2 when the second is, 0 for a tie.
    private static int FindMostSpecificType(Compilation compilation, ITypeSymbol first, ITypeSymbol second, ITypeSymbol? argumentType)
    {
        if (SymbolEqualityComparer.Default.Equals(first, argumentType))
        {
            return 1;
        }

        if (SymbolEqualityComparer.Default.Equals(second, argumentType))
        {
            return 2;
        }

        var firstFromSecond = IsBinderConversion(compilation, second, first);
        var secondFromFirst = IsBinderConversion(compilation, first, second);

        if (firstFromSecond == secondFromFirst)
        {
            return 0;
        }

        return firstFromSecond ? 2 : 1;
    }

    private static bool ReferencesMethodTypeParameter(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol typeParameter => typeParameter.TypeParameterKind == TypeParameterKind.Method,
        IArrayTypeSymbol array => ReferencesMethodTypeParameter(array.ElementType),
        IPointerTypeSymbol pointer => ReferencesMethodTypeParameter(pointer.PointedAtType),
        INamedTypeSymbol named => named.TypeArguments.Any(ReferencesMethodTypeParameter)
            || (named.ContainingType is { } containingType && ReferencesMethodTypeParameter(containingType)),
        _ => false,
    };

    // Mirrors the default binder's applicability check (and Type.IsAssignableFrom in its specificity check):
    // - a primitive parameter accepts only the CLR's primitive widening table, which is narrower than C#'s
    //   implicit numeric conversions (no int -> decimal, no conversions to nint/nuint) and also allows byte -> char;
    // - Nullable<T> is assignable from T, and Nullable<T> itself is assignable only to object and ValueType;
    // - everything else uses reference and boxing conversions. User-defined conversions exist only in C#.
    // An enum argument for a primitive parameter is accepted by the runtime (through its underlying type) but not
    // here, so those overloads are skipped: that can miss an ambiguity but never reports a false one for them.
    private static bool IsBinderConversion(Compilation compilation, ITypeSymbol from, ITypeSymbol to)
    {
        if (SymbolEqualityComparer.Default.Equals(from, to))
        {
            return true;
        }

        if (IsClrPrimitive(to.SpecialType))
        {
            return CanWidenPrimitive(from.SpecialType, to.SpecialType);
        }

        if (to.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return to is INamedTypeSymbol { TypeArguments.Length: 1 } nullable
                && SymbolEqualityComparer.Default.Equals(nullable.TypeArguments[0], from);
        }

        if (from.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return to.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType;
        }

        var conversion = compilation.ClassifyConversion(from, to);
        return conversion.IsImplicit && (conversion.IsReference || conversion.IsBoxing);
    }

    private static bool IsClrPrimitive(SpecialType type) => type is SpecialType.System_Boolean
        or SpecialType.System_Char
        or SpecialType.System_SByte
        or SpecialType.System_Byte
        or SpecialType.System_Int16
        or SpecialType.System_UInt16
        or SpecialType.System_Int32
        or SpecialType.System_UInt32
        or SpecialType.System_Int64
        or SpecialType.System_UInt64
        or SpecialType.System_Single
        or SpecialType.System_Double
        or SpecialType.System_IntPtr
        or SpecialType.System_UIntPtr;

    // The runtime's primitive widening table (DefaultBinder.CanChangePrimitive), excluding identity.
    private static bool CanWidenPrimitive(SpecialType from, SpecialType to) => from switch
    {
        SpecialType.System_Char => to is SpecialType.System_UInt16 or SpecialType.System_UInt32 or SpecialType.System_Int32
            or SpecialType.System_UInt64 or SpecialType.System_Int64 or SpecialType.System_Single or SpecialType.System_Double,
        SpecialType.System_SByte => to is SpecialType.System_Int16 or SpecialType.System_Int32 or SpecialType.System_Int64
            or SpecialType.System_Single or SpecialType.System_Double,
        SpecialType.System_Byte => to is SpecialType.System_Char or SpecialType.System_UInt16 or SpecialType.System_Int16
            or SpecialType.System_UInt32 or SpecialType.System_Int32 or SpecialType.System_UInt64 or SpecialType.System_Int64
            or SpecialType.System_Single or SpecialType.System_Double,
        SpecialType.System_Int16 => to is SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Single
            or SpecialType.System_Double,
        SpecialType.System_UInt16 => to is SpecialType.System_UInt32 or SpecialType.System_Int32 or SpecialType.System_UInt64
            or SpecialType.System_Int64 or SpecialType.System_Single or SpecialType.System_Double,
        SpecialType.System_Int32 => to is SpecialType.System_Int64 or SpecialType.System_Single or SpecialType.System_Double,
        SpecialType.System_UInt32 => to is SpecialType.System_UInt64 or SpecialType.System_Int64 or SpecialType.System_Single
            or SpecialType.System_Double,
        SpecialType.System_Int64 or SpecialType.System_UInt64 => to is SpecialType.System_Single or SpecialType.System_Double,
        SpecialType.System_Single => to is SpecialType.System_Double,
        _ => false,
    };
}

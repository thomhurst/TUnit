using System.Globalization;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Core.SourceGenerator.Extensions;
using TUnit.Core.SourceGenerator.Helpers;
using TUnit.Core.SourceGenerator.Models.Extracted;
using TUnit.Core.SourceGenerator.Models;

namespace TUnit.Core.SourceGenerator.Generators;

/// <summary>
/// V2 PropertyInjectionSourceGenerator using primitive-only models for proper incremental caching.
/// All symbol access happens in the transform step; only primitives are stored in the model.
/// </summary>
[Generator]
public sealed class PropertyInjectionSourceGenerator : IIncrementalGenerator
{
    public const string PropertyDataSourcesStep = "PropertyInjection_PropertyDataSources";
    public const string AsyncInitializersStep = "PropertyInjection_AsyncInitializers";
    public const string ConcreteGenericTypesStep = "PropertyInjection_ConcreteGenericTypes";

    // Generated code lives in namespace TUnit.Core, so type names need global:: and keyword escaping (@event)
    private static readonly SymbolDisplayFormat GlobalTypeNameFormat = DisplayFormats.CSharpType;

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var enabledProvider = GenerationEnabled.CreateProvider(context);

        // Pipeline 1: Find properties with IDataSourceAttribute and group by containing class
        // Partial properties can receive attributes from their other declaration.
        var propertyDataSources = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => node is PropertyDeclarationSyntax property
                    && (property.AttributeLists.Count > 0 || property.Modifiers.Any(SyntaxKind.PartialKeyword)),
                transform: static (ctx, _) => ExtractPropertyDataSource(ctx))
            .Where(static x => x is not null)
            .Select(static (x, _) => x!)
            .WithTrackingName(PropertyDataSourcesStep);

        // Collect and group by class
        var groupedByClass = propertyDataSources
            .Collect()
            .SelectMany(static (properties, _) => GroupPropertiesByClass(properties));

        var classesWithEnabled = groupedByClass.Combine(enabledProvider);

        context.RegisterSourceOutput(classesWithEnabled, static (ctx, data) =>
        {
            var (classModel, isEnabled) = data;
            if (!isEnabled || classModel.Properties.AsArray().Length == 0)
                return;
            GeneratePropertyInjectionSource(ctx, classModel);
        });

        // Pipeline 2: Find IAsyncInitializer types with properties returning IAsyncInitializer
        // A type can only implement an interface through a base list on one of its declarations.
        var asyncInitializers = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => node is TypeDeclarationSyntax { BaseList: not null },
                transform: static (ctx, _) => ExtractAsyncInitializerModel(ctx))
            .Where(static x => x is not null)
            .Select(static (x, _) => x!)
            .WithTrackingName(AsyncInitializersStep);

        var asyncInitializersWithEnabled = asyncInitializers
            .Collect()
            .SelectMany(static (models, _) => models.Distinct())
            .Combine(enabledProvider);

        context.RegisterSourceOutput(asyncInitializersWithEnabled, static (ctx, data) =>
        {
            var (model, isEnabled) = data;
            if (!isEnabled)
                return;
            GenerateInitializerPropertySource(ctx, model);
        });

        // Pipeline 3: Discover concrete generic types from inheritance chains and IDataSourceAttribute type arguments
        var concreteGenericTypes = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => IsConcreteGenericTypeCandidate(node),
                transform: static (ctx, _) => ExtractConcreteGenericTypes(ctx))
            .Where(static x => x.Length > 0)
            .SelectMany(static (types, _) => types)
            .WithTrackingName(ConcreteGenericTypesStep);

        // Collect and deduplicate by fully qualified type name
        var distinctConcreteGenerics = concreteGenericTypes
            .Collect()
            .SelectMany(static (types, _) => DeduplicateConcreteGenericTypes(types));

        var concreteGenericsWithEnabled = distinctConcreteGenerics.Combine(enabledProvider);

        // Pipeline 4 & 5: Generate source for concrete generic types
        context.RegisterSourceOutput(concreteGenericsWithEnabled, static (ctx, data) =>
        {
            var (model, isEnabled) = data;
            if (!isEnabled)
                return;

            // Generate property data source if the type has data source properties
            if (model.HasDataSourceProperties && model.DataSourceProperties.AsArray().Length > 0)
            {
                GenerateGenericPropertyInjectionSource(ctx, model);
            }

            // Generate initializer property source if the type has initializer properties
            if (model.Initializer is { } initializer)
            {
                GenerateInitializerPropertySource(ctx, initializer);
            }
        });
    }

    #region Property Data Source Extraction

    /// <summary>
    /// Intermediate model for a single property with data source (before grouping by class).
    /// </summary>
    private sealed record PropertyWithClass(
        string ClassFullyQualifiedName,
        string SafeClassName,
        PropertyDataSourceModel Property);

    private static PropertyWithClass? ExtractPropertyDataSource(GeneratorSyntaxContext context)
    {
        if (context.Node is not PropertyDeclarationSyntax propertyDecl)
            return null;

        var semanticModel = context.SemanticModel;
        if (semanticModel.GetDeclaredSymbol(propertyDecl) is not IPropertySymbol propertySymbol)
            return null;

        // Must have a setter
        if (propertySymbol.SetMethod == null)
            return null;

        var containingType = propertySymbol.ContainingType;
        if (containingType == null)
            return null;

        // Skip types that are not publicly accessible
        if (!IsPubliclyAccessible(containingType))
            return null;

        // Skip open generic types
        if (containingType.IsUnboundGenericType || containingType.TypeParameters.Length > 0)
            return null;

        // Find IDataSourceAttribute
        var dataSourceInterface = GetCompilationContext(semanticModel.Compilation).DataSourceInterface;
        if (dataSourceInterface == null)
            return null;

        AttributeData? dataSourceAttribute = null;
        foreach (var attr in propertySymbol.GetAttributes())
        {
            if (attr.AttributeClass != null &&
                attr.AttributeClass.AllInterfaces.Contains(dataSourceInterface, SymbolEqualityComparer.Default))
            {
                dataSourceAttribute = attr;
                break;
            }
        }

        if (dataSourceAttribute?.AttributeClass == null)
            return null;

        // Extract all data as primitives
        var propertyModel = ExtractPropertyModel(semanticModel.Compilation, containingType, propertySymbol, dataSourceAttribute);
        if (propertyModel == null) return null;

        return new PropertyWithClass(
            ClassFullyQualifiedName: containingType.GloballyQualified(),
            SafeClassName: GetSafeClassName(containingType),
            Property: propertyModel);
    }

    private static PropertyDataSourceModel? ExtractPropertyModel(Compilation compilation, INamedTypeSymbol target, IPropertySymbol property, AttributeData attribute, string? alias = null)
    {
        var containingType = property.ContainingType;
        var readable = property;
        while (readable.GetMethod == null && readable.OverriddenProperty is { } overridden)
            readable = overridden;

        var getter = readable.GetMethod;
        var setter = property.SetMethod!;
        if (getter == null)
        {
            // Only a nearer writable property hides an inherited write-only declaration.
            for (var owner = target; owner != null && !SymbolEqualityComparer.Default.Equals(owner, containingType); owner = owner.BaseType)
                if (owner.GetMembers(property.Name).OfType<IPropertySymbol>().Any(p => !p.IsIndexer && p.SetMethod != null)) return null;
        }
        if (property.GetMethod == null && readable.IsObsoleteError()) return null;
        // A virtual init must dispatch to the override. Its getter can read a
        // different backing field from the one on the annotated declaration.
        var virtualInit = setter.IsInitOnly && (setter.IsVirtual || setter.IsAbstract || setter.IsOverride);
        var useBackingField = setter.IsInitOnly && !virtualInit;
        if (property.IsObsoleteError() || getter?.IsObsoleteError() == true || (!useBackingField && setter.IsObsoleteError()))
            return null;

        // Check the actual accessors even when generating the closed base's own model.
        string? reflectedGetterOwner = null;
        if (virtualInit || (getter != null && (!compilation.IsSymbolAccessibleWithin(getter, compilation.Assembly) || OverridesObsoleteAccessor(getter))) ||
            (!setter.IsInitOnly && (!compilation.IsSymbolAccessibleWithin(setter, compilation.Assembly) || OverridesObsoleteAccessor(setter))))
        {
            if (!compilation.IsSymbolAccessibleWithin(containingType, compilation.Assembly) ||
                !CanReferenceType(compilation, containingType, alias == null ? null : target.ContainingAssembly) || !compilation.IsSymbolAccessibleWithin(property.Type, compilation.Assembly))
                return null;
            var depth = 0;
            for (var owner = target; owner != null && !SymbolEqualityComparer.Default.Equals(owner, readable.ContainingType); owner = owner.BaseType)
                depth++;
            reflectedGetterOwner = DeclaringTypeExpression(compilation, target, readable.ContainingType, depth, alias);
        }

        var propertyType = property.Type;
        var isNullableValueType = propertyType is INamedTypeSymbol
        {
            IsGenericType: true,
            ConstructedFrom.SpecialType: SpecialType.System_Nullable_T
        };

        // Check if the original property type is a type parameter (e.g., T Provider { get; })
        // We need to use the type parameter name in UnsafeAccessor for generic types
        string? propertyTypeAsTypeParameter = null;
        if (property.OriginalDefinition.Type is ITypeParameterSymbol typeParam)
        {
            propertyTypeAsTypeParameter = typeParam.Name;
        }

        // Format constructor arguments
        Func<ITypeSymbol, string>? aliasName = alias == null ? null : type => TypeName(type, target, alias);
        var ctorArgs = attribute.ConstructorArguments
            .Select(arg => FormatTypedConstant(arg, aliasName))
            .ToArray();

        // Format named arguments
        var namedArgs = attribute.NamedArguments
            .Select(na => new NamedArgModel
            {
                Name = na.Key,
                FormattedValue = FormatTypedConstant(na.Value, aliasName)
            })
            .ToArray();

        // For generic types, extract the open generic type definition and type parameters
        string? openGenericType = null;
        string? typeParameters = null;
        string? typeArguments = null;
        string? typeConstraints = null;

        if (containingType.IsGenericType)
        {
            var originalDefinition = containingType.OriginalDefinition;
            openGenericType = TypeName(originalDefinition, target, alias);
            typeParameters = string.Join(", ", originalDefinition.TypeParameters.Select(tp => tp.Name));
            typeArguments = string.Join(", ", containingType.TypeArguments.Select(ta => TypeName(ta, target, alias)));
            typeConstraints = GetTypeParameterConstraints(originalDefinition.TypeParameters, aliasName);
        }

        return new PropertyDataSourceModel
        {
            PropertyName = property.Name,
            PropertyTypeFullyQualified = aliasName?.Invoke(propertyType) ?? GetNonNullableTypeName(propertyType),
            PropertyTypeForTypeof = aliasName?.Invoke(propertyType) ?? GetNonNullableTypeString(propertyType),
            ContainingTypeFullyQualified = TypeName(containingType, target, alias),
            ContainingTypeClrName = GetClrTypeName(containingType),
            ContainingTypeOpenGeneric = openGenericType,
            GenericTypeParameters = typeParameters,
            GenericTypeArguments = typeArguments,
            GenericTypeConstraints = typeConstraints,
            IsInitOnly = useBackingField,
            IsContainingTypeGeneric = containingType.IsGenericType,
            IsContainingTypeValueType = containingType.IsValueType,
            ReflectedGetterOwner = reflectedGetterOwner,
            IsWriteOnly = getter == null,
            IsStatic = property.IsStatic,
            PropertyTypeAsTypeParameter = propertyTypeAsTypeParameter,
            IsValueType = propertyType.IsValueType,
            IsNullableValueType = isNullableValueType,
            AttributeTypeName = TypeName(attribute.AttributeClass!, target, alias),
            ConstructorArgs = new EquatableArray<string>(ctorArgs),
            NamedArgs = new EquatableArray<NamedArgModel>(namedArgs)
        };
    }

    private static IEnumerable<ClassPropertyInjectionModel> GroupPropertiesByClass(
        ImmutableArray<PropertyWithClass> properties)
    {
        return properties
            .GroupBy(p => p.ClassFullyQualifiedName)
            .Select(g => new ClassPropertyInjectionModel
            {
                ClassFullyQualifiedName = g.Key,
                SafeClassName = g.First().SafeClassName,
                Properties = new EquatableArray<PropertyDataSourceModel>(
                    g.Select(p => p.Property).Distinct().ToArray())
            });
    }

    #endregion

    #region IAsyncInitializer Extraction

    private static AsyncInitializerModel? ExtractAsyncInitializerModel(GeneratorSyntaxContext context)
    {
        if (context.Node is not TypeDeclarationSyntax typeDecl)
            return null;

        var semanticModel = context.SemanticModel;
        if (semanticModel.GetDeclaredSymbol(typeDecl) is not INamedTypeSymbol typeSymbol)
            return null;

        // Skip non-public/internal types
        if (!IsPubliclyAccessible(typeSymbol))
            return null;

        // Skip open generic types
        if (typeSymbol.IsUnboundGenericType || typeSymbol.TypeParameters.Length > 0)
            return null;

        var asyncInitializerInterface = GetCompilationContext(semanticModel.Compilation).AsyncInitializerInterface;
        if (asyncInitializerInterface == null)
            return null;

        if (!typeSymbol.AllInterfaces.Contains(asyncInitializerInterface, SymbolEqualityComparer.Default))
            return null;

        return CreateInitializerModel(semanticModel.Compilation, typeSymbol, asyncInitializerInterface, isConcreteGeneric: false);
    }

    private static AsyncInitializerModel? CreateInitializerModel(Compilation compilation, INamedTypeSymbol typeSymbol, INamedTypeSymbol asyncInitializerInterface, bool isConcreteGeneric)
    {
        // Even a registration containing only exclusions emits typeof for the target.
        if (!CanReferenceType(compilation, typeSymbol))
            return null;

        // Find properties that return IAsyncInitializer types
        var initializerProperties = new List<InitializerPropertyModel>();

        // A base that does not implement IAsyncInitializer has no registration of its own.
        // Walk derived-first so a hidden member cannot bind the emitted getter to a different property.
        var seen = new HashSet<(string Name, string Type)>();
        var hidden = new List<(string Name, string Type, bool DeclaredOnly, string? ReplacementExpression)>();
        List<(IPropertySymbol Property, int Depth)>? unreadable = null;
        var accessibleNames = new HashSet<string>(StringComparer.Ordinal);
        var depth = 0;
        for (var current = typeSymbol; current is { TypeKind: not TypeKind.Error, SpecialType: not SpecialType.System_Object }; current = current.BaseType, depth++)
        {
            var isTarget = SymbolEqualityComparer.Default.Equals(typeSymbol, current);
            foreach (var member in current.GetMembers())
            {
                // Generic nested types do not participate in lookup without type arguments.
                if (!member.CanBeReferencedByName || member is INamedTypeSymbol { Arity: > 0 })
                    continue;

                // Reflection includes non-public properties, but a private property is not inherited.
                var accessible = compilation.IsSymbolAccessibleWithin(member, compilation.Assembly);
                if (!accessible &&
                    (member is not IPropertySymbol { IsStatic: false, IsIndexer: false } ||
                     !isTarget && member.DeclaredAccessibility == Accessibility.Private))
                    continue;

                // A public getter excluded by a protected setter still participates in C# lookup.
                // Record accessible names before deciding which signatures to register.
                var requiresBaseCast = accessible && !accessibleNames.Add(member.Name);

                // A differently typed property can block C# lookup without hiding the base property
                // from reflection. A ref return has a by-ref PropertyType, not the initializer type.
                if (member is not IPropertySymbol { IsStatic: false, IsIndexer: false, RefKind: RefKind.None } property ||
                    property.Type is not INamedTypeSymbol { IsRefLikeType: false } propertyType ||
                    (!propertyType.AllInterfaces.Contains(asyncInitializerInterface, SymbolEqualityComparer.Default) &&
                     !SymbolEqualityComparer.Default.Equals(propertyType, asyncInitializerInterface)))
                    continue;

                // A setter-only override has CanRead == false in reflection even though C# can
                // bind its inherited getter. Neither it nor a hidden base getter should run.
                if (!accessible || property.GetMethod is not { } getter || !compilation.IsSymbolAccessibleWithin(getter, compilation.Assembly) ||
                    property.IsObsoleteError() || getter.IsObsoleteError() || !CanReferenceType(compilation, propertyType))
                {
                    (unreadable ??= new()).Add((property, depth));
                    continue;
                }

                // A descendant can hide one signature and leave another readable. The cached
                // merge chooses the first unblocked getter per name, including for overrides.
                var propertyTypeName = propertyType.GloballyQualified();
                if (!seen.Add((member.Name, propertyTypeName)))
                    continue;

                if (unreadable != null && !KeepGetterCandidate(compilation, typeSymbol, unreadable, property, propertyTypeName, hidden))
                    continue;

                // Concrete generics already register inherited-only getters. Ordinary types
                // without their own getters retain reflection discovery of non-public properties.
                if (!isConcreteGeneric && !isTarget && initializerProperties.Count == 0)
                    continue;

                var owner = DeclaringTypeExpression(compilation, typeSymbol, current, depth);
                string? getterExpression = null;
                if (requiresBaseCast && (!compilation.IsSymbolAccessibleWithin(current, compilation.Assembly) || !CanReferenceType(compilation, current)))
                {
                    // The replacement supplies the cached getter. Keep its original position
                    // ahead of older declarations with the same name but a different type.
                    hidden.Add((property.Name, propertyTypeName, false, DeclaredProperty(owner, property.Name, propertyTypeName)));
                }
                else if (!OverridesObsoleteAccessor(getter))
                    getterExpression = $"(({(requiresBaseCast ? current : typeSymbol).GloballyQualified()})obj).{IdentifierHelper.Escape(property.Name)}";

                initializerProperties.Add(new InitializerPropertyModel
                {
                    PropertyName = property.Name,
                    GetterExpression = getterExpression,
                    DeclaringTypeExpression = owner,
                    IsFallback = !isTarget,
                    PropertyTypeFullyQualified = propertyTypeName
                });
            }
        }

        if (initializerProperties.Count == 0 && hidden.Count == 0)
            return null;

        return new AsyncInitializerModel
        {
            TypeFullyQualified = typeSymbol.GloballyQualified(),
            SafeTypeName = isConcreteGeneric ? GetSafeClassName(typeSymbol) + "_Generic" : GetSafeClassName(typeSymbol),
            Properties = new EquatableArray<InitializerPropertyModel>(initializerProperties.ToArray()),
            HiddenProperties = new EquatableArray<(string Name, string Type, bool DeclaredOnly, string? ReplacementExpression)>(hidden.ToArray())
        };
    }

    private static bool KeepGetterCandidate(Compilation compilation, INamedTypeSymbol target, List<(IPropertySymbol Property, int Depth)> unreadable, IPropertySymbol property,
        string propertyTypeName, List<(string Name, string Type, bool DeclaredOnly, string? ReplacementExpression)> hidden)
    {
        // The list is derived-first. A private hider takes precedence on this type only.
        // Descendants still need the nearest inherited declaration for the same signature.
        foreach (var (blocker, depth) in unreadable)
        {
            if (blocker.Name != property.Name)
                continue;

            var sameType = compilation.ClassifyConversion(blocker.Type, property.Type).IsIdentity;
            // A base delegate dispatches to an override even with a covariant return.
            // A new obsolete getter leaves the independent ancestor slot usable.
            if (blocker.GetMethod is { } replacement &&
                (blocker.IsObsoleteError() || replacement.IsObsoleteError() || blocker.ContainingType.IsObsoleteError()))
            {
                for (var ancestor = replacement.OverriddenMethod; ancestor != null; ancestor = ancestor.OverriddenMethod)
                {
                    if (!SymbolEqualityComparer.Default.Equals(ancestor, property.GetMethod)) continue;
                    // The exclusion belongs to the override. A nearer implementation
                    // getter may be absent from the consumer's reference assembly.
                    var declaration = depth == 0 ? null : DeclaredProperty(
                        DeclaringTypeExpression(compilation, target, blocker.ContainingType, depth), blocker.Name,
                        sameType ? propertyTypeName : null);
                    hidden.Add((property.Name, propertyTypeName, false, declaration));
                    return false;
                }
                if (sameType) return false;
                continue;
            }
            if (!sameType) continue;

            // A nearer internal getter can be missing from the reference assembly.
            // Preserve the actual declaring type even when the base needs an extern alias.
            var replacementOwner = depth == 0 && blocker.GetMethod == null
                ? null
                : DeclaringTypeExpression(compilation, target, blocker.ContainingType, depth);
            var declaredOnly = blocker.DeclaredAccessibility == Accessibility.Private;
            hidden.Add((property.Name, propertyTypeName, declaredOnly, replacementOwner == null ? null : DeclaredProperty(replacementOwner, property.Name, propertyTypeName)));
            if (!declaredOnly)
            {
                // Retain a readable replacement's position ahead of older, differently typed
                // getters. The merge substitutes the replacement before invoking any delegate.
                return blocker.GetMethod != null;
            }
        }

        return true;
    }

    // The generated file has no extern aliases, file-local declarations, unsafe or obsolete context.
    #endregion

    #region Concrete Generic Type Discovery

    /// <summary>
    /// Extracts concrete generic types from the current syntax node (type declarations and properties).
    /// Looks for concrete generic types in:
    /// 1. Inheritance chains (base types)
    /// 2. IDataSourceAttribute type arguments
    /// </summary>
    private static EquatableArray<ConcreteGenericTypeModel> ExtractConcreteGenericTypes(GeneratorSyntaxContext context)
    {
        var semanticModel = context.SemanticModel;
        var compilationContext = GetCompilationContext(semanticModel.Compilation);

        var dataSourceInterface = compilationContext.DataSourceInterface;
        var asyncInitializerInterface = compilationContext.AsyncInitializerInterface;

        if (dataSourceInterface == null || asyncInitializerInterface == null)
            return EquatableArray<ConcreteGenericTypeModel>.Empty;

        var results = new List<ConcreteGenericTypeModel>();
        // Discovery from type declarations (inheritance chains)
        if (context.Node is TypeDeclarationSyntax typeDecl)
        {
            if (semanticModel.GetDeclaredSymbol(typeDecl) is INamedTypeSymbol typeSymbol)
            {
                // Walk inheritance chain to find concrete generic base types
                var baseType = typeSymbol.BaseType;
                while (baseType != null && baseType.SpecialType != SpecialType.System_Object)
                {
                    if (IsConcreteGenericType(baseType))
                    {
                        var model = GetConcreteGenericModel(compilationContext, baseType);
                        if (model != null)
                        {
                            results.Add(model);
                        }
                    }
                    baseType = baseType.BaseType;
                }

                // Check implemented interfaces for concrete generics
                foreach (var iface in typeSymbol.AllInterfaces)
                {
                    if (IsConcreteGenericType(iface))
                    {
                        var model = GetConcreteGenericModel(compilationContext, iface);
                        if (model != null)
                        {
                            results.Add(model);
                        }
                    }
                }
            }
        }

        // Discovery from property declarations (IDataSourceAttribute type arguments)
        if (context.Node is PropertyDeclarationSyntax propertyDecl)
        {
            if (semanticModel.GetDeclaredSymbol(propertyDecl) is IPropertySymbol propertySymbol)
            {
                foreach (var attr in propertySymbol.GetAttributes())
                {
                    if (attr.AttributeClass == null)
                        continue;

                    // Check if attribute implements IDataSourceAttribute
                    if (!attr.AttributeClass.AllInterfaces.Contains(dataSourceInterface, SymbolEqualityComparer.Default))
                        continue;

                    // Check attribute type arguments for concrete generic types
                    DiscoverGenericTypesFromTypeArguments(attr.AttributeClass, compilationContext, results);

                    // Check constructor arguments for type parameters
                    foreach (var ctorArg in attr.ConstructorArguments)
                    {
                        // Handle arrays - iterate over values to find concrete generic types
                        if (ctorArg.Kind == TypedConstantKind.Array)
                        {
                            foreach (var arrayElement in ctorArg.Values)
                            {
                                if (arrayElement.Value is INamedTypeSymbol elementType && IsConcreteGenericType(elementType))
                                {
                                    var model = GetConcreteGenericModel(compilationContext, elementType);
                                    if (model != null)
                                    {
                                        results.Add(model);
                                    }
                                }
                            }
                            continue;
                        }

                        if (ctorArg.Value is INamedTypeSymbol argType && IsConcreteGenericType(argType))
                        {
                            var model = GetConcreteGenericModel(compilationContext, argType);
                            if (model != null)
                            {
                                results.Add(model);
                            }
                        }
                    }
                }

                // Also check if the property type itself is a concrete generic
                if (propertySymbol.Type is INamedTypeSymbol propertyType && IsConcreteGenericType(propertyType))
                {
                    var model = GetConcreteGenericModel(compilationContext, propertyType);
                    if (model != null)
                    {
                        results.Add(model);
                    }
                }
            }
        }

        return results.ToEquatableArray();
    }

    /// <summary>
    /// Recursively discovers concrete generic types from type arguments.
    /// </summary>
    private static void DiscoverGenericTypesFromTypeArguments(
        INamedTypeSymbol typeSymbol,
        InjectionCompilationContext compilationContext,
        List<ConcreteGenericTypeModel> results)
    {
        if (!typeSymbol.IsGenericType)
            return;

        foreach (var typeArg in typeSymbol.TypeArguments)
        {
            if (typeArg is INamedTypeSymbol namedTypeArg)
            {
                if (IsConcreteGenericType(namedTypeArg))
                {
                    var model = GetConcreteGenericModel(compilationContext, namedTypeArg);
                    if (model != null)
                    {
                        results.Add(model);
                    }
                }

                // Recurse into nested type arguments
                if (namedTypeArg.IsGenericType)
                {
                    DiscoverGenericTypesFromTypeArguments(namedTypeArg, compilationContext, results);
                }
            }
        }
    }

    /// <summary>
    /// Checks if a type is a concrete instantiation of a generic type (not an open generic).
    /// </summary>
    private static bool IsConcreteGenericType(INamedTypeSymbol type)
    {
        return type.IsGenericType && !type.IsUnboundGenericType && type.TypeArguments.All(t => t.TypeKind != TypeKind.TypeParameter);
    }

    /// <summary>
    /// Gets the ConcreteGenericTypeModel for a discovered concrete generic type, computing it once per compilation.
    /// Returns null if the type doesn't have any relevant properties or interfaces.
    /// </summary>
    private static ConcreteGenericTypeModel? GetConcreteGenericModel(InjectionCompilationContext compilationContext, INamedTypeSymbol concreteType)
    {
        if (compilationContext.ConcreteGenericModels.TryGetValue(concreteType, out var model))
        {
            return model;
        }

        return compilationContext.ConcreteGenericModels.GetOrAdd(concreteType, CreateConcreteGenericModel(compilationContext, concreteType));
    }

    /// <summary>
    /// Creates a ConcreteGenericTypeModel for a discovered concrete generic type.
    /// Returns null if the type doesn't have any relevant properties or interfaces.
    /// </summary>
    private static ConcreteGenericTypeModel? CreateConcreteGenericModel(
        InjectionCompilationContext compilationContext,
        INamedTypeSymbol concreteType)
    {
        var dataSourceInterface = compilationContext.DataSourceInterface!;
        var asyncInitializerInterface = compilationContext.AsyncInitializerInterface!;

        // Check if this type implements IAsyncInitializer
        var implementsIAsyncInitializer = concreteType.AllInterfaces.Contains(asyncInitializerInterface, SymbolEqualityComparer.Default);

        // Find data source properties (walk inheritance chain)
        var dataSourceProperties = new List<PropertyDataSourceModel>();
        // A closed base can exist only in the consumer, while its declaration is visible
        // through an extern alias. Its registration must survive alongside the fixture's own.
        var aliases = compilationContext.Compilation.GetMetadataReference(concreteType.ContainingAssembly)?.Properties.Aliases;
        var alias = aliases is { Length: > 0 } names && !names.Contains("global") ? names[0] : null;

        var currentType = concreteType;
        while (currentType is { TypeKind: not TypeKind.Error, SpecialType: not SpecialType.System_Object })
        {
            if (!compilationContext.CanDeclareDataSourceProperties(currentType.ContainingAssembly))
            {
                currentType = currentType.BaseType;
                continue;
            }

            foreach (var member in currentType.GetMembers())
            {
                if (member is not IPropertySymbol { IsIndexer: false } property)
                    continue;

                // Check for IDataSourceAttribute on property
                if (property.SetMethod != null)
                {
                    foreach (var attr in property.GetAttributes())
                    {
                        if (attr.AttributeClass != null &&
                            attr.AttributeClass.AllInterfaces.Contains(dataSourceInterface, SymbolEqualityComparer.Default))
                        {
                            if (ExtractPropertyModel(compilationContext.Compilation, concreteType, property, attr, alias) is { } model)
                                dataSourceProperties.Add(model);
                            break;
                        }
                    }
                }
            }

            currentType = currentType.BaseType;
        }

        // Only return a model if the type has something relevant
        var hasDataSourceProperties = dataSourceProperties.Count > 0;
        var initializer = implementsIAsyncInitializer
            ? CreateInitializerModel(compilationContext.Compilation, concreteType, asyncInitializerInterface, isConcreteGeneric: true)
            : null;

        if (!hasDataSourceProperties && initializer == null)
            return null;

        if (!CanReferenceType(compilationContext.Compilation, concreteType, alias == null ? null : concreteType.ContainingAssembly))
            return null;

        return new ConcreteGenericTypeModel
        {
            ConcreteTypeFullyQualified = TypeName(concreteType, concreteType, alias),
            ExternAlias = alias,
            SafeTypeName = alias == null ? GetSafeClassName(concreteType) : alias + "_" + GetSafeClassName(concreteType),
            ImplementsIAsyncInitializer = implementsIAsyncInitializer,
            HasDataSourceProperties = hasDataSourceProperties,
            DataSourceProperties = new EquatableArray<PropertyDataSourceModel>(dataSourceProperties.ToArray()),
            Initializer = initializer
        };
    }

    /// <summary>
    /// Deduplicates concrete generic type models by their fully qualified name.
    /// </summary>
    private static IEnumerable<ConcreteGenericTypeModel> DeduplicateConcreteGenericTypes(
        ImmutableArray<ConcreteGenericTypeModel> types)
    {
        var seen = new HashSet<string>();
        foreach (var type in types)
        {
            if (seen.Add(type.ConcreteTypeFullyQualified))
            {
                yield return type;
            }
        }
    }

    /// <summary>
    /// Cheap syntactic filter for <see cref="ExtractConcreteGenericTypes"/>. Only a declaration with a base
    /// list can have a generic base type or interface (an implicit record IEquatable&lt;T&gt; has no
    /// relevant properties), and only an attributed property or one whose type can name a generic type
    /// can yield a concrete generic type.
    /// </summary>
    private static bool IsConcreteGenericTypeCandidate(SyntaxNode node)
    {
        return node switch
        {
            TypeDeclarationSyntax typeDeclaration => typeDeclaration.BaseList is not null,
            PropertyDeclarationSyntax property => property.AttributeLists.Count > 0 || MayNameConcreteGenericType(property.Type),
            _ => false
        };
    }

    private static bool MayNameConcreteGenericType(TypeSyntax type)
    {
        return type switch
        {
            NullableTypeSyntax nullable => MayNameConcreteGenericType(nullable.ElementType),
            RefTypeSyntax refType => MayNameConcreteGenericType(refType.Type),
            // Keywords, arrays, pointers and function pointers never bind to a named generic type;
            // tuples bind to System.ValueTuple, which has no data source or initializer properties.
            PredefinedTypeSyntax or ArrayTypeSyntax or PointerTypeSyntax or FunctionPointerTypeSyntax or TupleTypeSyntax => false,
            // Any other name may be generic, directly or through a using alias.
            _ => true
        };
    }

    #endregion

    #region Compilation Context

    private static readonly ConditionalWeakTable<Compilation, InjectionCompilationContext> CompilationContexts = new();

    private static InjectionCompilationContext GetCompilationContext(Compilation compilation) =>
        CompilationContexts.GetValue(compilation, static c => new InjectionCompilationContext(c));

    /// <summary>
    /// Per-compilation symbol lookups and caches shared by every node transform of this generator.
    /// </summary>
    private sealed class InjectionCompilationContext(Compilation compilation)
    {
        private readonly ConcurrentDictionary<IAssemblySymbol, bool> _canDeclareDataSourceProperties = new(SymbolEqualityComparer.Default);
        private readonly Lazy<SemanticModel> _generatedFile = new(() =>
        {
            // Binding in a consumer file would pick up its file-local types. Metadata lookup alone
            // misses cases where a consumer type shadows a namespace in a generated C# name.
            var tree = CSharpSyntaxTree.Create(SyntaxFactory.CompilationUnit(), (CSharpParseOptions?)compilation.SyntaxTrees.FirstOrDefault()?.Options);
            return compilation.AddSyntaxTrees(tree).GetSemanticModel(tree);
        });

        public bool BindsInGeneratedFile(INamedTypeSymbol type)
        {
            var name = SyntaxFactory.ParseTypeName(type.GloballyQualified());
            var bound = _generatedFile.Value.GetSpeculativeTypeInfo(0, name, SpeculativeBindingOption.BindAsTypeOrNamespace);
            // Type arguments were checked separately. Source symbols belong to the original compilation.
            return bound.Type is INamedTypeSymbol { TypeKind: not TypeKind.Error } resolved &&
                   SymbolEqualityComparer.Default.Equals((resolved.TupleUnderlyingType ?? resolved).OriginalDefinition, (type.TupleUnderlyingType ?? type).OriginalDefinition);
        }

        public INamedTypeSymbol? DataSourceInterface { get; } = compilation.GetTypeByMetadataName("TUnit.Core.IDataSourceAttribute");

        public INamedTypeSymbol? AsyncInitializerInterface { get; } = compilation.GetTypeByMetadataName("TUnit.Core.Interfaces.IAsyncInitializer");

        public Compilation Compilation => compilation;

        // Keyed including nullability because the models contain nullable-annotated display strings.
        public ConcurrentDictionary<INamedTypeSymbol, ConcreteGenericTypeModel?> ConcreteGenericModels { get; } = new(SymbolEqualityComparer.IncludeNullability);

        /// <summary>
        /// An attribute in an assembly's metadata requires a (transitive) reference to the assembly that
        /// declares its interfaces, so an assembly that cannot reach IDataSourceAttribute's assembly cannot
        /// declare a property with a data source attribute.
        /// </summary>
        public bool CanDeclareDataSourceProperties(IAssemblySymbol? assembly)
        {
            var dataSourceAssembly = DataSourceInterface?.ContainingAssembly;
            if (assembly is null || dataSourceAssembly is null)
            {
                return true;
            }

            if (_canDeclareDataSourceProperties.TryGetValue(assembly, out var canDeclare))
            {
                return canDeclare;
            }

            return _canDeclareDataSourceProperties.GetOrAdd(assembly, ReferencesAssembly(assembly, dataSourceAssembly.Identity.Name));
        }

        private bool ReferencesAssembly(IAssemblySymbol assembly, string targetAssemblyName)
        {
            if (SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly))
            {
                return true;
            }

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Stack<IAssemblySymbol>();
            pending.Push(assembly);

            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (!visited.Add(current.Identity.Name))
                {
                    continue;
                }

                if (string.Equals(current.Identity.Name, targetAssemblyName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                foreach (var module in current.Modules)
                {
                    foreach (var referencedAssembly in module.ReferencedAssemblySymbols)
                    {
                        pending.Push(referencedAssembly);
                    }
                }
            }

            return false;
        }
    }

    #endregion

    #region Code Generation

    private static void GeneratePropertyInjectionSource(SourceProductionContext context, ClassPropertyInjectionModel model)
    {
        // Stable (per-build deterministic) hash of the full type name. SafeClassName collapses every
        // separator to '_', so two types whose FQNs differ only in '.' vs '_' share a SafeClassName;
        // the hash keeps both the source-class name and the merged-.cctor field unique.
        var stableHash = FileNameHelper.GetStableHashCode(model.ClassFullyQualifiedName).ToString("x8", CultureInfo.InvariantCulture);
        var sourceClassName = $"PropertyInjectionSource_{stableHash}";
        var fileName = $"{model.SafeClassName}_PropertyInjection.g.cs";

        var sb = new StringBuilder();
        WriteFileHeader(sb);

        sb.AppendLine("namespace TUnit.Core");
        sb.AppendLine("{");

        // Property source class
        sb.AppendLine($"internal sealed class {sourceClassName} : IPropertySource");
        sb.AppendLine("{");
        sb.AppendLine($"    public Type Type => typeof({model.ClassFullyQualifiedName});");
        sb.AppendLine("    public bool ShouldInitialize => true;");
        sb.AppendLine();

        // Generate UnsafeAccessor methods for init-only properties on non-generic types
        foreach (var prop in model.Properties)
        {
            if (prop.IsInitOnly && !prop.IsContainingTypeGeneric)
            {
                var backingFieldName = $"<{prop.PropertyName}>k__BackingField";

                // For non-generic types: use regular UnsafeAccessor on .NET 8+
                sb.AppendLine("#if NET8_0_OR_GREATER");
                sb.AppendLine($"    [global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = \"{backingFieldName}\")]");
                sb.AppendLine($"    private static extern ref {prop.PropertyTypeFullyQualified} Get{prop.PropertyName}BackingField({(prop.IsContainingTypeValueType ? "ref " : "")}{prop.ContainingTypeFullyQualified} instance);");
                sb.AppendLine("#endif");
                sb.AppendLine();
            }
        }

        // GetPropertyMetadata method
        sb.AppendLine("    public IEnumerable<PropertyInjectionMetadata> GetPropertyMetadata()");
        sb.AppendLine("    {");

        foreach (var prop in model.Properties)
        {
            GeneratePropertyMetadata(sb, prop, model.ClassFullyQualifiedName, model.SafeClassName);
        }

        sb.AppendLine("    }");
        GenerateInjectionFactories(sb, model.Properties);
        sb.AppendLine("}");

        // Generate generic accessor classes for init-only properties on generic types
        // These must be outside the property source class and be generic themselves
        foreach (var prop in model.Properties)
        {
            if (prop.IsInitOnly && prop.IsContainingTypeGeneric && prop.GenericTypeParameters != null && prop.ContainingTypeOpenGeneric != null)
            {
                var backingFieldName = $"<{prop.PropertyName}>k__BackingField";
                var accessorClassName = $"{model.SafeClassName}_{prop.PropertyName}_GenericAccessor";
                var constraintsClause = prop.GenericTypeConstraints != null ? $" {prop.GenericTypeConstraints}" : "";
                // Use type parameter name if property type is a type parameter (e.g., T), otherwise use concrete type
                var returnType = prop.PropertyTypeAsTypeParameter ?? prop.PropertyTypeFullyQualified;

                sb.AppendLine();
                sb.AppendLine("#if NET9_0_OR_GREATER");
                sb.AppendLine($"internal static class {accessorClassName}<{prop.GenericTypeParameters}>{constraintsClause}");
                sb.AppendLine("{");
                sb.AppendLine($"    [global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = \"{backingFieldName}\")]");
                sb.AppendLine($"    public static extern ref {returnType} GetBackingField({(prop.IsContainingTypeValueType ? "ref " : "")}{prop.ContainingTypeOpenGeneric} instance);");
                sb.AppendLine("}");
                sb.AppendLine("#endif");
            }
        }

        sb.AppendLine("}");

        // Contribute a static field initializer to the shared TUnit_PropertyRegistration partial
        // instead of a per-class [ModuleInitializer]. All contributions merge into one .cctor.
        sb.AppendLine("namespace TUnit.Generated");
        sb.AppendLine("{");
        sb.AppendLine("internal static partial class TUnit_PropertyRegistration");
        sb.AppendLine("{");
        sb.AppendLine($"static readonly int _r_{model.SafeClassName}_PropSource_{stableHash} = global::TUnit.Core.PropertySourceRegistry.Register(typeof({model.ClassFullyQualifiedName}), new global::TUnit.Core.{sourceClassName}());");
        sb.AppendLine("}");
        sb.AppendLine("}");

        context.AddSource(fileName, sb.ToString());
    }

    private static void GenerateInjectionFactories(StringBuilder sb, EquatableArray<PropertyDataSourceModel> properties)
    {
        var getter = false;
        var setter = false;
        foreach (var property in properties)
        {
            if (property.ReflectedGetterOwner == null) continue;
            getter |= !property.IsWriteOnly;
            setter |= !property.IsInitOnly;
        }
        if (getter) GenerateAccessorFactory(sb, "CreateGetter", setter: false);
        if (setter) GenerateAccessorFactory(sb, "CreateSetter", setter: true);
    }

    private static void GeneratePropertyMetadata(StringBuilder sb, PropertyDataSourceModel prop, string classTypeName, string safeClassName)
    {
        var ctorArgsStr = string.Join(", ", prop.ConstructorArgs);

        if (prop.IsContainingTypeValueType && !prop.IsStatic)
        {
            // Resolve legacy setters once when metadata is collected, not per injection.
            sb.AppendLine("#if !NET8_0_OR_GREATER");
            sb.AppendLine($"        var property_{prop.PropertyName} = typeof({prop.ContainingTypeFullyQualified}).GetProperty(\"{prop.PropertyName}\", global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.Instance);");
            sb.AppendLine("#endif");
        }

        sb.AppendLine("        yield return new PropertyInjectionMetadata");
        sb.AppendLine("        {");
        sb.AppendLine($"            PropertyName = \"{prop.PropertyName}\",");
        sb.AppendLine($"            PropertyType = typeof({prop.PropertyTypeForTypeof}),");
        sb.AppendLine($"            ContainingType = typeof({prop.ContainingTypeFullyQualified}),");

        // CreateDataSource delegate
        sb.AppendLine("            CreateDataSource = () =>");
        sb.AppendLine("            {");
        sb.AppendLine($"                var dataSource = new {prop.AttributeTypeName}({ctorArgsStr});");

        foreach (var namedArg in prop.NamedArgs)
        {
            sb.AppendLine($"                dataSource.{namedArg.Name} = {namedArg.FormattedValue};");
        }

        sb.AppendLine("                return dataSource;");
        sb.AppendLine("            },");

        if (prop.ReflectedGetterOwner != null)
        {
            // The annotated setter and the readable declaration can be on different types.
            if (!prop.IsWriteOnly)
            {
                var getter = DeclaredProperty(prop.ReflectedGetterOwner, prop.PropertyName, prop.PropertyTypeForTypeof, prop.IsStatic);
                sb.AppendLine($"            GetProperty = CreateGetter({getter}!),");
            }
            if (!prop.IsInitOnly)
            {
                var setter = DeclaredProperty($"typeof({prop.ContainingTypeFullyQualified})", prop.PropertyName, prop.PropertyTypeForTypeof, prop.IsStatic);
                sb.AppendLine($"            SetProperty = CreateSetter({setter}!)");
                sb.AppendLine("        };");
                sb.AppendLine();
                return;
            }
        }
        else if (!prop.IsWriteOnly && prop.IsStatic)
        {
            sb.AppendLine($"            GetProperty = static _ => {prop.ContainingTypeFullyQualified}.{prop.PropertyName},");
        }
        else if (!prop.IsWriteOnly && prop.IsContainingTypeValueType)
        {
            // A lazy getter can mutate the box. Older targets use the cached reflection getter.
            sb.AppendLine("#if NET8_0_OR_GREATER");
            sb.AppendLine($"            GetProperty = static instance => global::System.Runtime.CompilerServices.Unsafe.Unbox<{classTypeName}>(instance).{prop.PropertyName},");
            sb.AppendLine("#endif");
        }
        else if (!prop.IsWriteOnly)
        {
            sb.AppendLine($"            GetProperty = static instance => (({classTypeName})instance).{prop.PropertyName},");
        }

        // SetProperty delegate
        sb.AppendLine("            SetProperty = (instance, value) =>");
        sb.AppendLine("            {");
        if (prop.IsContainingTypeValueType && !prop.IsStatic)
        {
            // Mutate the payload of the original box, rather than a struct copy.
            sb.AppendLine("#if NET8_0_OR_GREATER");
            sb.AppendLine($"                ref var typedInstance = ref global::System.Runtime.CompilerServices.Unsafe.Unbox<{classTypeName}>(instance);");
        }
        else
        {
            sb.AppendLine($"                var typedInstance = ({classTypeName})instance;");
        }

        var castExpression = GetPropertyCastExpression(prop);

        if (prop.IsInitOnly)
        {
            if (prop.IsContainingTypeGeneric && prop.GenericTypeArguments != null)
            {
                // For generic types: .NET 9+ uses generic accessor class, older versions use reflection
                var accessorClassName = $"{safeClassName}_{prop.PropertyName}_GenericAccessor";

                sb.AppendLine("#if NET9_0_OR_GREATER");
                sb.AppendLine($"                {accessorClassName}<{prop.GenericTypeArguments}>.GetBackingField({(prop.IsContainingTypeValueType ? "ref " : "")}typedInstance) = {castExpression};");
                sb.AppendLine("#else");
                sb.AppendLine($"                var backingField = typeof({prop.ContainingTypeFullyQualified}).GetField(\"<{prop.PropertyName}>k__BackingField\",");
                sb.AppendLine("                    global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.NonPublic);");
                sb.AppendLine($"                backingField.SetValue({(prop.IsContainingTypeValueType ? "instance" : "typedInstance")}, value);");
                sb.AppendLine("#endif");
            }
            else
            {
                // For non-generic types: .NET 8+ uses UnsafeAccessor
                sb.AppendLine("#if NET8_0_OR_GREATER");
                if (prop.ContainingTypeFullyQualified != classTypeName)
                {
                    sb.AppendLine($"                Get{prop.PropertyName}BackingField(({prop.ContainingTypeFullyQualified})typedInstance) = {castExpression};");
                }
                else
                {
                    sb.AppendLine($"                Get{prop.PropertyName}BackingField({(prop.IsContainingTypeValueType ? "ref " : "")}typedInstance) = {castExpression};");
                }
                sb.AppendLine("#else");
                sb.AppendLine($"                var backingField = typeof({prop.ContainingTypeFullyQualified}).GetField(\"<{prop.PropertyName}>k__BackingField\",");
                sb.AppendLine("                    global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.NonPublic);");
                sb.AppendLine($"                backingField.SetValue({(prop.IsContainingTypeValueType ? "instance" : "typedInstance")}, value);");
                sb.AppendLine("#endif");
            }
        }
        else if (prop.IsStatic)
        {
            sb.AppendLine($"                {prop.ContainingTypeFullyQualified}.{prop.PropertyName} = {castExpression};");
        }
        else
        {
            sb.AppendLine($"                typedInstance.{prop.PropertyName} = {castExpression};");
        }

        if (prop.IsContainingTypeValueType && !prop.IsStatic)
        {
            sb.AppendLine("#else");
            sb.AppendLine($"                property_{prop.PropertyName}.SetValue(instance, value);");
            sb.AppendLine("#endif");
        }

        sb.AppendLine("            }");
        sb.AppendLine("        };");
        sb.AppendLine();
    }

    private static void GenerateInitializerPropertySource(SourceProductionContext context, AsyncInitializerModel model)
    {
        var stableHash = FileNameHelper.GetStableHashCode(model.TypeFullyQualified).ToString("x8", CultureInfo.InvariantCulture);
        var fileName = $"{model.SafeTypeName}_{stableHash}_InitializerProperties.g.cs";

        var sb = new StringBuilder();
        WriteGeneratedFileHeader(sb);
        sb.AppendLine("using System;");
        sb.AppendLine("using TUnit.Core.Discovery;");
        sb.AppendLine();
        sb.AppendLine("namespace TUnit.Generated;");
        sb.AppendLine();

        // Contribute a static field initializer to the shared TUnit_PropertyRegistration partial
        // instead of a per-type [ModuleInitializer]. All contributions merge into one .cctor.
        sb.AppendLine("internal static partial class TUnit_PropertyRegistration");
        sb.AppendLine("{");
        sb.AppendLine($"    static readonly int _r_{model.SafeTypeName}_InitProps_{stableHash} = InitializerPropertyRegistry.Register(typeof({model.TypeFullyQualified}), new InitializerPropertyInfo[]");
        sb.AppendLine("    {");

        string? getterFactory = null;
        foreach (var prop in model.Properties)
        {
            sb.AppendLine("        new InitializerPropertyInfo");
            sb.AppendLine("        {");
            sb.AppendLine($"            PropertyName = \"{prop.PropertyName}\",");
            sb.AppendLine($"            PropertyType = typeof({prop.PropertyTypeFullyQualified}),");
            sb.AppendLine($"            DeclaringType = {prop.DeclaringTypeExpression},");
            if (prop.IsFallback)
                sb.AppendLine("            IsFallback = true,");
            if (prop.GetterExpression != null)
                sb.AppendLine($"            GetValue = static obj => {prop.GetterExpression}");
            else
            {
                getterFactory ??= $"CreateGetter_{model.SafeTypeName}_{stableHash}";
                var property = DeclaredProperty(prop.DeclaringTypeExpression, prop.PropertyName, prop.PropertyTypeFullyQualified);
                sb.AppendLine($"            GetValue = {getterFactory}({property})");
            }
            sb.AppendLine("        },");
        }

        var hidden = model.HiddenProperties.AsArray();
        if (hidden.Length == 0)
            sb.AppendLine("    }, global::System.Array.Empty<(string, global::System.Type, bool, global::System.Reflection.PropertyInfo)>());");
        else
        {
            sb.AppendLine("    }, new (string, global::System.Type, bool, global::System.Reflection.PropertyInfo)[]");
            sb.AppendLine("    {");
            foreach (var p in hidden)
            {
                // Look up only the exact declaration. A trimmed setter must never
                // cause a lookup on the leaf to resolve to an unrelated ancestor getter.
                var replacement = p.ReplacementExpression ?? "null";
                sb.AppendLine($"        (\"{p.Name}\", typeof({p.Type}), {(p.DeclaredOnly ? "true" : "false")}, {replacement}),");
            }
            sb.AppendLine("    });");
        }
        if (getterFactory != null)
            GenerateAccessorFactory(sb, getterFactory, setter: false);
        sb.AppendLine("}");

        context.AddSource(fileName, sb.ToString());
    }

    /// <summary>
    /// Generates property injection source for a concrete generic type.
    /// Similar to GeneratePropertyInjectionSource but uses ConcreteGenericTypeModel.
    /// </summary>
    private static void GenerateGenericPropertyInjectionSource(SourceProductionContext context, ConcreteGenericTypeModel model)
    {
        // See GeneratePropertyInjectionSource: deterministic hash disambiguates SafeTypeName collisions.
        var stableHash = FileNameHelper.GetStableHashCode(model.ConcreteTypeFullyQualified).ToString("x8", CultureInfo.InvariantCulture);
        var sourceClassName = $"PropertyInjectionSource_Generic_{stableHash}";
        var fileName = $"{model.SafeTypeName}_Generic_PropertyInjection.g.cs";

        var sb = new StringBuilder();
        WriteFileHeader(sb, model.ExternAlias);

        sb.AppendLine("namespace TUnit.Core");
        sb.AppendLine("{");

        // Property source class
        sb.AppendLine($"internal sealed class {sourceClassName} : IPropertySource");
        sb.AppendLine("{");
        sb.AppendLine($"    public Type Type => typeof({model.ConcreteTypeFullyQualified});");
        sb.AppendLine("    public bool ShouldInitialize => true;");
        sb.AppendLine();

        // Generate UnsafeAccessor methods for init-only properties on non-generic types
        foreach (var prop in model.DataSourceProperties)
        {
            if (prop.IsInitOnly && !prop.IsContainingTypeGeneric)
            {
                var backingFieldName = $"<{prop.PropertyName}>k__BackingField";

                // For non-generic types: use regular UnsafeAccessor on .NET 8+
                sb.AppendLine("#if NET8_0_OR_GREATER");
                sb.AppendLine($"    [global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = \"{backingFieldName}\")]");
                sb.AppendLine($"    private static extern ref {prop.PropertyTypeFullyQualified} Get{prop.PropertyName}BackingField({(prop.IsContainingTypeValueType ? "ref " : "")}{prop.ContainingTypeFullyQualified} instance);");
                sb.AppendLine("#endif");
                sb.AppendLine();
            }
        }

        // GetPropertyMetadata method
        sb.AppendLine("    public IEnumerable<PropertyInjectionMetadata> GetPropertyMetadata()");
        sb.AppendLine("    {");

        foreach (var prop in model.DataSourceProperties)
        {
            // The closed type can hide the injected property. Bind both accessors
            // to the same declaration identified by the metadata.
            GeneratePropertyMetadata(sb, prop, prop.ContainingTypeFullyQualified, model.SafeTypeName);
        }

        sb.AppendLine("    }");
        GenerateInjectionFactories(sb, model.DataSourceProperties);
        sb.AppendLine("}");

        // Generate generic accessor classes for init-only properties on generic types
        foreach (var prop in model.DataSourceProperties)
        {
            if (prop.IsInitOnly && prop.IsContainingTypeGeneric && prop.GenericTypeParameters != null && prop.ContainingTypeOpenGeneric != null)
            {
                var backingFieldName = $"<{prop.PropertyName}>k__BackingField";
                var accessorClassName = $"{model.SafeTypeName}_{prop.PropertyName}_GenericAccessor";
                var constraintsClause = prop.GenericTypeConstraints != null ? $" {prop.GenericTypeConstraints}" : "";
                // Use type parameter name if property type is a type parameter (e.g., T), otherwise use concrete type
                var returnType = prop.PropertyTypeAsTypeParameter ?? prop.PropertyTypeFullyQualified;

                sb.AppendLine();
                sb.AppendLine("#if NET9_0_OR_GREATER");
                sb.AppendLine($"internal static class {accessorClassName}<{prop.GenericTypeParameters}>{constraintsClause}");
                sb.AppendLine("{");
                sb.AppendLine($"    [global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = \"{backingFieldName}\")]");
                sb.AppendLine($"    public static extern ref {returnType} GetBackingField({(prop.IsContainingTypeValueType ? "ref " : "")}{prop.ContainingTypeOpenGeneric} instance);");
                sb.AppendLine("}");
                sb.AppendLine("#endif");
            }
        }

        sb.AppendLine("}");

        // Contribute a static field initializer to the shared TUnit_PropertyRegistration partial
        // instead of a per-type [ModuleInitializer]. All contributions merge into one .cctor.
        sb.AppendLine("namespace TUnit.Generated");
        sb.AppendLine("{");
        sb.AppendLine("internal static partial class TUnit_PropertyRegistration");
        sb.AppendLine("{");
        sb.AppendLine($"static readonly int _r_{model.SafeTypeName}_Generic_PropSource_{stableHash} = global::TUnit.Core.PropertySourceRegistry.Register(typeof({model.ConcreteTypeFullyQualified}), new global::TUnit.Core.{sourceClassName}());");
        sb.AppendLine("}");
        sb.AppendLine("}");

        context.AddSource(fileName, sb.ToString());
    }

    #endregion

    #region Helper Methods

    // C# diagnoses calls through a valid override when its original virtual
    // accessor is obsolete with error. Bind the actual declaration instead.
    private static bool OverridesObsoleteAccessor(IMethodSymbol accessor)
    {
        for (var current = accessor.OverriddenMethod; current != null; current = current.OverriddenMethod)
            if (current.IsObsoleteError() || current.AssociatedSymbol?.IsObsoleteError() == true) return true;
        return false;
    }

    // An alias-only base can declare a getter or setter without a name we can emit.
    private static string DeclaringTypeExpression(Compilation compilation, INamedTypeSymbol target, INamedTypeSymbol owner, int depth, string? alias = null)
        => depth == 0 || (compilation.IsSymbolAccessibleWithin(owner, compilation.Assembly) && CanReferenceType(compilation, owner))
            ? $"typeof({TypeName(owner, target, alias)})"
            : $"typeof({TypeName(target, target, alias)})" + string.Concat(Enumerable.Repeat(".BaseType!", depth));

    private static string TypeName(ITypeSymbol type, INamedTypeSymbol target, string? alias)
    {
        if (alias == null) return type.ToDisplayString(GlobalTypeNameFormat);
        if (type.TypeKind == TypeKind.Dynamic) return "object";

        // Each generic argument can come from a different assembly. Qualify only names
        // from the aliased reference, leaving global:: intact for the rest.
        var parts = type.ToDisplayParts(GlobalTypeNameFormat);
        var name = new StringBuilder();
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].ToString() == "global" && i + 1 < parts.Length && parts[i + 1].ToString() == "::")
            {
                var j = i + 2;
                while (j < parts.Length && parts[j].Symbol is INamespaceSymbol) j += 2;
                if (j < parts.Length && SymbolEqualityComparer.Default.Equals(parts[j].Symbol?.ContainingAssembly, target.ContainingAssembly))
                {
                    name.Append('@').Append(alias);
                    continue;
                }
            }
            name.Append(parts[i].ToString());
        }
        return name.ToString();
    }

    private static bool CanReferenceType(Compilation compilation, ITypeSymbol type, IAssemblySymbol? aliasedAssembly = null)
    {
        if (type is IArrayTypeSymbol array)
            return CanReferenceType(compilation, array.ElementType, aliasedAssembly);
        if (type is not INamedTypeSymbol named)
            return type.TypeKind == TypeKind.Dynamic;
        if (named.IsFileLocal || named.IsObsoleteError() || named.TypeKind == TypeKind.Error)
            return false;
        if (named.ContainingType is { } containing && !CanReferenceType(compilation, containing, aliasedAssembly))
            return false;
        foreach (var argument in named.TypeArguments)
        {
            if (!CanReferenceType(compilation, argument, aliasedAssembly))
                return false;
        }

        if (SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, compilation.Assembly) ||
            (aliasedAssembly != null && SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, aliasedAssembly)))
            return true;
        return GetCompilationContext(compilation).BindsInGeneratedFile(named);
    }

    private static string DeclaredProperty(string owner, string name, string? type, bool isStatic = false)
        => $"{owner}.GetProperty(\"{name}\", global::System.Reflection.BindingFlags.DeclaredOnly | " +
           $"global::System.Reflection.BindingFlags.{(isStatic ? "Static" : "Instance")} | global::System.Reflection.BindingFlags.Public | " +
           $"global::System.Reflection.BindingFlags.NonPublic, null, {(type == null ? "null" : $"typeof({type})")}, global::System.Type.EmptyTypes, null)";

    // Bind reflection once. Both registries expose delegates directly, so their
    // callers should see the same exception as a direct property access.
    private static void GenerateAccessorFactory(StringBuilder sb, string name, bool setter)
    {
        var result = setter ? "Action<object, object>" : "Func<object, object>";
        sb.AppendLine($"    private static global::System.{result} {name}(global::System.Reflection.PropertyInfo property)");
        sb.AppendLine(setter ? "        => (obj, value) =>" : "        => obj =>");
        sb.AppendLine("        {");
        sb.AppendLine(setter ? "            try { property.SetValue(obj, value); }" : "            try { return property?.GetValue(obj); }");
        sb.AppendLine("            catch (global::System.Reflection.TargetInvocationException ex) when (ex.InnerException != null)");
        sb.AppendLine("            {");
        sb.AppendLine("                global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();");
        sb.AppendLine("                throw;");
        sb.AppendLine("            }");
        sb.AppendLine("        };");
    }

    private static void WriteFileHeader(StringBuilder sb, string? alias = null)
    {
        WriteGeneratedFileHeader(sb);
        if (alias != null) sb.AppendLine($"extern alias @{alias};");
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using TUnit.Core;");
        sb.AppendLine("using TUnit.Core.Interfaces.SourceGenerator;");
        sb.AppendLine("using TUnit.Core.Enums;");
        sb.AppendLine("using System.Linq;");
        sb.AppendLine();
    }

    private static void WriteGeneratedFileHeader(StringBuilder sb)
    {
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#pragma warning disable");
        sb.AppendLine();
    }

    private static bool IsPubliclyAccessible(INamedTypeSymbol typeSymbol)
    {
        if (typeSymbol.IsFileLocal || typeSymbol.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
        {
            return false;
        }

        var containingType = typeSymbol.ContainingType;
        while (containingType != null)
        {
            if (containingType.IsFileLocal || containingType.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
            {
                return false;
            }

            if (containingType.IsUnboundGenericType || containingType.TypeParameters.Length > 0)
            {
                return false;
            }

            containingType = containingType.ContainingType;
        }

        return true;
    }

    private static string GetSafeClassName(INamedTypeSymbol classSymbol)
    {
        // Identifier fragments need raw names; keyword escapes belong only in type expressions.
        var fullyQualified = classSymbol.ToDisplayString(DisplayFormats.FullyQualifiedGenericWithGlobalPrefix);
        return fullyQualified
            .Replace("global::", "")
            .Replace(".", "_")
            .Replace("<", "_")
            .Replace(">", "_")
            .Replace(",", "_")
            .Replace(" ", "")
            .Replace("`", "_")
            .Replace("+", "_");
    }

    private static string GetPropertyCastExpression(PropertyDataSourceModel prop)
    {
        if (prop.IsValueType && !prop.IsNullableValueType)
        {
            return $"({prop.PropertyTypeFullyQualified})value!";
        }
        return $"({prop.PropertyTypeFullyQualified})value";
    }

    private static string FormatTypedConstant(TypedConstant constant, Func<ITypeSymbol, string>? aliasName)
    {
        return constant.Kind switch
        {
            TypedConstantKind.Primitive when constant.Value is string str => $"\"{EscapeString(str)}\"",
            TypedConstantKind.Primitive when constant.Value is bool b => b ? "true" : "false",
            TypedConstantKind.Primitive when constant.Value is char c => $"'{EscapeChar(c)}'",
            TypedConstantKind.Primitive => constant.Value.ToInvariantString() ?? "null",
            TypedConstantKind.Enum => FormatEnumConstant(constant, aliasName),
            TypedConstantKind.Type => FormatTypeConstant(constant, aliasName),
            TypedConstantKind.Array => FormatArrayConstant(constant, aliasName),
            _ => constant.Value.ToInvariantString() ?? "null"
        };
    }

    private static string EscapeString(string str)
    {
        return str
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\n", "\\n")
            .Replace("\r", "\\r")
            .Replace("\t", "\\t");
    }

    private static string EscapeChar(char c)
    {
        return c switch
        {
            '\\' => "\\\\",
            '\'' => "\\'",
            '\n' => "\\n",
            '\r' => "\\r",
            '\t' => "\\t",
            _ => c.ToString()
        };
    }

    private static string FormatArrayConstant(TypedConstant constant, Func<ITypeSymbol, string>? aliasName)
    {
        if (constant.Type is IArrayTypeSymbol arrayType)
        {
            var elementTypeName = aliasName?.Invoke(arrayType.ElementType) ?? GetNonNullableTypeString(arrayType.ElementType);
            var elements = string.Join(", ", constant.Values.Select(value => FormatTypedConstant(value, aliasName)));
            return $"new {elementTypeName}[] {{ {elements} }}";
        }

        var fallbackElements = string.Join(", ", constant.Values.Select(value => FormatTypedConstant(value, aliasName)));
        return $"new object[] {{ {fallbackElements} }}";
    }

    private static string FormatEnumConstant(TypedConstant constant, Func<ITypeSymbol, string>? aliasName)
    {
        if (constant is { Type: not null, Value: not null })
        {
            var enumTypeName = aliasName?.Invoke(constant.Type) ?? constant.Type.ToDisplayString(GlobalTypeNameFormat);
            return $"({enumTypeName}){constant.Value.ToInvariantString()}";
        }
        return constant.Value.ToInvariantString() ?? "null";
    }

    private static string FormatTypeConstant(TypedConstant constant, Func<ITypeSymbol, string>? aliasName)
    {
        if (constant.Value is ITypeSymbol typeSymbol)
        {
            var displayString = aliasName?.Invoke(typeSymbol) ?? GetNonNullableTypeString(typeSymbol);
            return $"typeof({displayString})";
        }
        return $"typeof({constant.Value.ToInvariantString()})";
    }

    private static string GetNonNullableTypeString(ITypeSymbol typeSymbol)
    {
        if (typeSymbol.NullableAnnotation == NullableAnnotation.Annotated)
        {
            if (typeSymbol is INamedTypeSymbol { IsReferenceType: true })
            {
                return typeSymbol.WithNullableAnnotation(NullableAnnotation.NotAnnotated).GloballyQualified();
            }
        }

        // Nullable<T> is a distinct CLR type. Exact accessor lookup must retain it.
        if (typeSymbol is INamedTypeSymbol { IsGenericType: true, ConstructedFrom.SpecialType: SpecialType.System_Nullable_T })
        {
            return typeSymbol.GloballyQualified();
        }

        var displayString = typeSymbol.GloballyQualified();

        if (displayString.EndsWith("?", StringComparison.Ordinal))
        {
            displayString = displayString.TrimEnd('?');
        }

        return displayString;
    }

    private static string GetNonNullableTypeName(ITypeSymbol typeSymbol) => GetNonNullableTypeString(typeSymbol);

    /// <summary>
    /// Converts a type symbol to CLR type name format suitable for Type.GetType() and UnsafeAccessorType.
    /// For generic types, produces format like: "Namespace.Type`1[[TypeArg, Assembly]]"
    /// </summary>
    private static string? GetClrTypeName(INamedTypeSymbol typeSymbol)
    {
        if (!typeSymbol.IsGenericType)
        {
            return null; // Not needed for non-generic types
        }

        var sb = new StringBuilder();

        // Build the namespace and containing types
        if (typeSymbol.ContainingNamespace != null && !typeSymbol.ContainingNamespace.IsGlobalNamespace)
        {
            sb.Append(typeSymbol.ContainingNamespace.ToDisplayString());
            sb.Append('.');
        }

        // Handle nested types
        var containingTypes = new Stack<INamedTypeSymbol>();
        var current = typeSymbol.ContainingType;
        while (current != null)
        {
            containingTypes.Push(current);
            current = current.ContainingType;
        }

        foreach (var containingType in containingTypes)
        {
            sb.Append(containingType.MetadataName);
            sb.Append('+');
        }

        // Add the type name with generic arity (e.g., "GenericType`1")
        sb.Append(typeSymbol.MetadataName);

        // Add type arguments in CLR format: [[TypeArg1, Assembly], [TypeArg2, Assembly]]
        if (typeSymbol.TypeArguments.Length > 0)
        {
            sb.Append('[');
            for (int i = 0; i < typeSymbol.TypeArguments.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('[');
                sb.Append(GetAssemblyQualifiedTypeName(typeSymbol.TypeArguments[i]));
                sb.Append(']');
            }
            sb.Append(']');
        }

        // Add assembly name for the containing type
        if (typeSymbol.ContainingAssembly != null)
        {
            sb.Append(", ");
            sb.Append(typeSymbol.ContainingAssembly.Name);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Gets the assembly-qualified type name for a type symbol.
    /// </summary>
    private static string GetAssemblyQualifiedTypeName(ITypeSymbol typeSymbol)
    {
        var sb = new StringBuilder();

        // Handle generic types recursively
        if (typeSymbol is INamedTypeSymbol { IsGenericType: true } namedType)
        {
            // Build namespace
            if (namedType.ContainingNamespace != null && !namedType.ContainingNamespace.IsGlobalNamespace)
            {
                sb.Append(namedType.ContainingNamespace.ToDisplayString());
                sb.Append('.');
            }

            // Handle nested types
            var containingTypes = new Stack<INamedTypeSymbol>();
            var current = namedType.ContainingType;
            while (current != null)
            {
                containingTypes.Push(current);
                current = current.ContainingType;
            }

            foreach (var containingType in containingTypes)
            {
                sb.Append(containingType.MetadataName);
                sb.Append('+');
            }

            sb.Append(namedType.MetadataName);

            // Add type arguments recursively
            if (namedType.TypeArguments.Length > 0)
            {
                sb.Append('[');
                for (int i = 0; i < namedType.TypeArguments.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append('[');
                    sb.Append(GetAssemblyQualifiedTypeName(namedType.TypeArguments[i]));
                    sb.Append(']');
                }
                sb.Append(']');
            }
        }
        else if (typeSymbol is INamedTypeSymbol simpleNamedType)
        {
            // Build namespace
            if (simpleNamedType.ContainingNamespace != null && !simpleNamedType.ContainingNamespace.IsGlobalNamespace)
            {
                sb.Append(simpleNamedType.ContainingNamespace.ToDisplayString());
                sb.Append('.');
            }

            // Handle nested types
            var containingTypes = new Stack<INamedTypeSymbol>();
            var current = simpleNamedType.ContainingType;
            while (current != null)
            {
                containingTypes.Push(current);
                current = current.ContainingType;
            }

            foreach (var containingType in containingTypes)
            {
                sb.Append(containingType.MetadataName);
                sb.Append('+');
            }

            sb.Append(simpleNamedType.MetadataName);
        }
        else
        {
            // Fallback for other type kinds (arrays, pointers, etc.)
            sb.Append(typeSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                .Replace("global::", ""));
        }

        // Add assembly name
        if (typeSymbol.ContainingAssembly != null)
        {
            sb.Append(", ");
            sb.Append(typeSymbol.ContainingAssembly.Name);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Generates type parameter constraints string (e.g., "where T : class" or "where T1 : class where T2 : struct, new()").
    /// </summary>
    private static string? GetTypeParameterConstraints(ImmutableArray<ITypeParameterSymbol> typeParameters, Func<ITypeSymbol, string>? aliasName)
    {
        var constraintParts = new List<string>();

        foreach (var tp in typeParameters)
        {
            var constraints = new List<string>();

            // Primary constraints (must come first)
            if (tp.HasReferenceTypeConstraint)
            {
                constraints.Add("class");
            }
            else if (tp.HasUnmanagedTypeConstraint)
            {
                // Checked before HasValueTypeConstraint: 'unmanaged' also sets that flag,
                // so the 'struct' branch would silently downgrade the constraint (#6471)
                constraints.Add("unmanaged");
            }
            else if (tp.HasValueTypeConstraint)
            {
                constraints.Add("struct");
            }
            else if (tp.HasNotNullConstraint)
            {
                constraints.Add("notnull");
            }

            // Type constraints (base class and interfaces)
            foreach (var constraintType in tp.ConstraintTypes)
            {
                constraints.Add(aliasName?.Invoke(constraintType) ?? constraintType.ToDisplayString(GlobalTypeNameFormat));
            }

            // Constructor constraint (must come last)
            if (tp.HasConstructorConstraint)
            {
                constraints.Add("new()");
            }

            if (constraints.Count > 0)
            {
                constraintParts.Add($"where {tp.Name} : {string.Join(", ", constraints)}");
            }
        }

        return constraintParts.Count > 0 ? string.Join(' ', constraintParts) : null;
    }

    #endregion
}

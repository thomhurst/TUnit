using System.Globalization;
using Microsoft.CodeAnalysis;
using TUnit.Core.SourceGenerator.Extensions;
using TUnit.Core.SourceGenerator.Models;

namespace TUnit.Core.SourceGenerator.CodeGenerators.Helpers;

public static class InstanceFactoryGenerator
{
    /// <summary>
    /// Checks if the given type has a ClassConstructor attribute on the class/base types OR at the assembly level.
    /// </summary>
    public static bool HasClassConstructorAttribute(INamedTypeSymbol namedTypeSymbol)
    {
        var hasOnClass = namedTypeSymbol.GetAttributesIncludingBaseTypes()
            .Any(a => a.AttributeClass?.GloballyQualifiedNonGeneric() == WellKnownFullyQualifiedClassNames.ClassConstructorAttribute.WithGlobalPrefix);

        if (hasOnClass)
        {
            return true;
        }

        return namedTypeSymbol.ContainingAssembly.GetAttributes()
            .Any(a => a.AttributeClass?.GloballyQualifiedNonGeneric() == WellKnownFullyQualifiedClassNames.ClassConstructorAttribute.WithGlobalPrefix);
    }

    /// <summary>
    /// Generates the ClassConstructor throw-stub InstanceFactory.
    /// </summary>
    public static void GenerateClassConstructorStub(CodeWriter writer)
    {
        writer.AppendLine("InstanceFactory = static (typeArgs, args) =>");
        writer.AppendLine("{");
        writer.Indent();
        GenerateClassConstructorStubBody(writer);
        writer.Unindent();
        writer.AppendLine("},");
    }

    private static void GenerateClassConstructorStubBody(CodeWriter writer)
    {
        writer.AppendLine("// ClassConstructor attribute is present - instance creation handled at runtime");
        writer.AppendLine("throw new global::System.NotSupportedException(\"Instance creation for classes with ClassConstructor attribute is handled at runtime\");");
    }

    /// <summary>
    /// Generates code to create an instance of a type with proper required property handling.
    /// This handles required properties that don't have data sources by initializing them with defaults.
    /// </summary>
    public static void GenerateInstanceCreation(CodeWriter writer, ITypeSymbol typeSymbol, string variableName)
    {
        var className = typeSymbol.GloballyQualified();
        // Use GetAllRequiredProperties because even properties with data sources need to be
        // initialized in the object initializer to satisfy C#'s required modifier constraint.
        // The actual values will be populated by the data sources at runtime.
        var requiredProperties = RequiredPropertyHelper.GetAllRequiredProperties(typeSymbol).ToArray();

        if (requiredProperties.Length == 0)
        {
            writer.AppendLine($"{variableName} = new {className}();");
        }
        else
        {
            writer.AppendLine($"{variableName} = new {className}()");
            writer.AppendLine("{");
            writer.Indent();
            foreach (var property in requiredProperties)
            {
                var defaultValue = RequiredPropertyHelper.GetDefaultValueForType(property.Type);
                writer.AppendLine($"{property.Name} = {defaultValue},");
            }
            writer.Unindent();
            writer.AppendLine("};");
        }
    }

    public static void GenerateInstanceFactory(CodeWriter writer, ITypeSymbol typeSymbol)
    {
        GenerateInstanceFactory(writer, typeSymbol, null);
    }

    public static void GenerateInstanceFactory(CodeWriter writer, ITypeSymbol typeSymbol, TestMethodMetadata? testMethod)
    {
        var className = typeSymbol.GloballyQualified();

        // Check if the class has a ClassConstructor attribute first (class, base types, or assembly level)
        if (typeSymbol is INamedTypeSymbol namedTypeSymbol && HasClassConstructorAttribute(namedTypeSymbol))
        {
            GenerateClassConstructorStub(writer);
            return;
        }

        // Check if this is a generic type definition
        if (typeSymbol is INamedTypeSymbol { IsGenericType: true } namedType && namedType.TypeArguments.Any(ta => ta is ITypeParameterSymbol))
        {
            // Generate factory that uses MakeGenericType
            GenerateGenericInstanceFactory(writer, namedType);
            return;
        }

        if (typeSymbol.HasParameterizedConstructor())
        {
            var constructor = GetPrimaryConstructor(typeSymbol);
            if (constructor != null)
            {
                GenerateTypedConstructorCall(writer, className, constructor);
            }
            else
            {
                writer.AppendLine("InstanceFactory = null,");
            }
        }
        else
        {
            // For classes with default constructor, check for ALL required properties
            var requiredProperties = RequiredPropertyHelper.GetAllRequiredProperties(typeSymbol);

            if (!requiredProperties.Any())
            {
                writer.AppendLine($"InstanceFactory = static (typeArgs, args) => new {className}(),");
            }
            else
            {
                writer.AppendLine($"InstanceFactory = static (typeArgs, args) => new {className}()");
                writer.AppendLine("{");
                writer.Indent();

                foreach (var property in requiredProperties)
                {
                    var defaultValue = RequiredPropertyHelper.GetDefaultValueForType(property.Type);
                    writer.AppendLine($"{property.Name} = {defaultValue},");
                }

                writer.Unindent();
                writer.AppendLine("},");
            }
        }
    }

    /// <summary>
    /// Generates the InstanceFactory as a named static method instead of a lambda,
    /// to avoid generating a &lt;&gt;c display class.
    /// </summary>
    public static void GenerateInstanceFactoryAsMethod(CodeWriter writer, ITypeSymbol typeSymbol)
    {
        var className = typeSymbol.GloballyQualified();

        writer.AppendLine($"private static {className} __CreateInstance(global::System.Type[] typeArgs, object?[] args)");
        writer.AppendLine("{");
        writer.Indent();

        if (typeSymbol is INamedTypeSymbol namedTypeSymbol && HasClassConstructorAttribute(namedTypeSymbol))
        {
            GenerateClassConstructorStubBody(writer);
        }
        else if (typeSymbol.HasParameterizedConstructor())
        {
            var constructor = GetPrimaryConstructor(typeSymbol);
            if (constructor != null)
            {
                GenerateConstructorSelectionBody(writer, className, constructor);
            }
            else
            {
                writer.AppendLine("return null!;");
            }
        }
        else
        {
            var requiredProperties = RequiredPropertyHelper.GetAllRequiredProperties(typeSymbol);

            if (!requiredProperties.Any())
            {
                writer.AppendLine($"return new {className}();");
            }
            else
            {
                writer.AppendLine($"return new {className}()");
                writer.AppendLine("{");
                writer.Indent();

                foreach (var property in requiredProperties)
                {
                    var defaultValue = RequiredPropertyHelper.GetDefaultValueForType(property.Type);
                    writer.AppendLine($"{property.Name} = {defaultValue},");
                }

                writer.Unindent();
                writer.AppendLine("};");
            }
        }

        writer.Unindent();
        writer.AppendLine("}");
    }

    /// <summary>
    /// Pre-generates the instance factory method body as a string.
    /// Used by the per-class helper pipeline where ISymbol is available during the transform step
    /// but not during source output.
    /// </summary>
    /// <param name="selectedAtCompileTime">
    /// The constructor every class row of this instantiation selected at generation time: the factory calls it rather
    /// than choosing again from the closed parameter types, which can pick a different one (#7883 review).
    /// </param>
    public static string GenerateInstanceFactoryBody(ITypeSymbol typeSymbol, IMethodSymbol? constructor = null, string? requiredConstructorCache = null,
        IMethodSymbol? selectedAtCompileTime = null)
    {
        var bodyWriter = new CodeWriter(includeHeader: false);
        var className = typeSymbol.GloballyQualified();

        if (typeSymbol is INamedTypeSymbol namedTypeSymbol && HasClassConstructorAttribute(namedTypeSymbol))
        {
            GenerateClassConstructorStubBody(bodyWriter);
        }
        else if (typeSymbol.HasParameterizedConstructor())
        {
            constructor ??= GetPrimaryConstructor(typeSymbol);
            if (constructor != null)
            {
                GenerateConstructorSelectionBody(bodyWriter, className, selectedAtCompileTime ?? constructor, requiredConstructorCache,
                    dispatch: selectedAtCompileTime is null);
            }
            else
            {
                bodyWriter.AppendLine("return null!;");
            }
        }
        else
        {
            var requiredProperties = RequiredPropertyHelper.GetAllRequiredProperties(typeSymbol);

            if (!requiredProperties.Any())
            {
                bodyWriter.AppendLine($"return new {className}();");
            }
            else
            {
                bodyWriter.AppendLine($"return new {className}()");
                bodyWriter.AppendLine("{");
                bodyWriter.Indent();

                foreach (var property in requiredProperties)
                {
                    var defaultValue = RequiredPropertyHelper.GetDefaultValueForType(property.Type);
                    bodyWriter.AppendLine($"{property.Name} = {defaultValue},");
                }

                bodyWriter.Unindent();
                bodyWriter.AppendLine("};");
            }
        }

        return bodyWriter.ToString();
    }

    private static IMethodSymbol? GetPrimaryConstructor(ITypeSymbol typeSymbol)
    {
        // Materialize constructors once to avoid multiple enumerations
        var constructors = typeSymbol.GetMembers()
            .OfType<IMethodSymbol>()
            .Where(m => m.MethodKind == MethodKind.Constructor && !m.IsStatic)
            .ToArray();

        // First, check for constructors marked with [TestConstructor]
        foreach (var constructor in constructors)
        {
            if (constructor.GetAttributes().Any(a =>
                a.AttributeClass?.ToDisplayString() == WellKnownFullyQualifiedClassNames.TestConstructorAttribute.WithoutGlobalPrefix))
            {
                return constructor;
            }
        }

        // If no [TestConstructor] found, use existing logic
        var orderedConstructors = constructors.OrderByDescending(c => c.Parameters.Length).ToArray();

        if (orderedConstructors.Length == 1)
        {
            return orderedConstructors[0];
        }

        var publicConstructors = orderedConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public).ToArray();
        return publicConstructors.Length == 1 ? publicConstructors[0] : publicConstructors.FirstOrDefault();
    }

    public static void GenerateRequiredConstructorCache(CodeWriter writer, ITypeSymbol type, IMethodSymbol? constructor, string cacheName)
    {
        // With row-dispatched constructors, each candidate that must not be called through `new` gets its own cache.
        if (GetRowDispatchConstructors(type) is { } candidates)
        {
            for (var k = 0; k < candidates.Length; k++)
            {
                if (NeedsConstructorCache(type, candidates[k], candidates))
                {
                    WriteConstructorCache(writer, type, candidates[k], $"{cacheName}_{k.ToString(CultureInfo.InvariantCulture)}");
                }
            }

            return;
        }

        // A fixed constructor (a [TestConstructor], or the only candidate) whose closed parameter list matches another
        // public constructor's cannot be called with `new` alone, so it is cached too.
        if (constructor is not null && HasIdenticalClosedSignature(constructor))
        {
            WriteConstructorCache(writer, type, constructor, cacheName);
            return;
        }

        if (constructor == null ||
            constructor.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute") ||
            (!RequiredPropertyHelper.GetAllRequiredProperties(type).Any() && !RequiredPropertyHelper.GetAllRequiredFields(type).Any()))
        {
            return;
        }

        // A direct C# new expression must assign every required member, which overwrites values
        // initialized by the class. Cache the exact selected constructor instead, preserving those
        // values and retaining the same argument conversions as the ordinary typed factory.
        // Closed generic overloads can have identical parameter types (C<T>(T) and C<T>(int)
        // when T is int). Preserve the selected declaration's ordinal instead of rebinding its
        // closed signature. GetConstructors returns public instance constructors in metadata
        // order, matching the declaration order used by GetClassRowConstructor.
        WriteConstructorCache(writer, type, constructor, cacheName);
    }

    private static void WriteConstructorCache(CodeWriter writer, ITypeSymbol type, IMethodSymbol constructor, string cacheName)
    {
        var publicConstructors = constructor.ContainingType.InstanceConstructors
            .Where(static c => c.DeclaredAccessibility == Accessibility.Public)
            .ToArray();
        var constructorIndex = Array.FindIndex(publicConstructors,
            candidate => SymbolEqualityComparer.Default.Equals(candidate, constructor));
        writer.AppendLine($"private static readonly global::System.Reflection.ConstructorInfo {cacheName} = typeof({type.GloballyQualified()}).GetConstructors()[{constructorIndex.ToString(CultureInfo.InvariantCulture)}];");
    }

    /// <summary>
    /// Whether a dispatched constructor is invoked through its cached ConstructorInfo: it must keep values that required
    /// members are initialized with (a `new` expression would overwrite them), or another candidate has the same closed
    /// parameter list, so `new` could not bind to it alone (#7883 review).
    /// </summary>
    internal static bool NeedsConstructorCache(ITypeSymbol type, IMethodSymbol candidate, IMethodSymbol[] candidates)
    {
        var setsRequiredMembers = candidate.GetAttributes().Any(static a =>
            a.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute");
        if (!setsRequiredMembers && (RequiredPropertyHelper.GetAllRequiredProperties(type).Any() || RequiredPropertyHelper.GetAllRequiredFields(type).Any()))
        {
            return true;
        }

        return candidates.Any(other => !SymbolEqualityComparer.Default.Equals(other, candidate)
            && other.Parameters.Length == candidate.Parameters.Length
            && other.Parameters.Zip(candidate.Parameters, static (a, b) => SymbolEqualityComparer.Default.Equals(a.Type, b.Type) && a.RefKind == b.RefKind).All(static same => same));
    }

    private static void GenerateTypedConstructorCall(CodeWriter writer, string className, IMethodSymbol constructor)
    {
        writer.AppendLine("InstanceFactory = static (typeArgs, args) =>");
        writer.AppendLine("{");
        writer.Indent();
        GenerateConstructorSelectionBody(writer, className, constructor);
        writer.Unindent();
        writer.AppendLine("},");
    }

    /// <summary>
    /// The public constructors a row chooses among at run time: several public constructors and none marked
    /// <c>[TestConstructor]</c>, in declaration order. Null when the constructor does not depend on the row.
    /// Reflection mode applies the same rule (<c>ConstructorRowInference</c>, #7365).
    /// </summary>
    internal static IMethodSymbol[]? GetRowDispatchConstructors(ITypeSymbol typeSymbol)
    {
        if (typeSymbol is not INamedTypeSymbol namedType)
        {
            return null;
        }

        var publicConstructors = namedType.InstanceConstructors
            .Where(static c => c.DeclaredAccessibility == Accessibility.Public)
            .ToArray();
        if (publicConstructors.Length < 2 || publicConstructors.Any(static c => c.GetAttributes().Any(static a =>
                a.AttributeClass?.ToDisplayString() == WellKnownFullyQualifiedClassNames.TestConstructorAttribute.WithoutGlobalPrefix)))
        {
            return null;
        }

        return publicConstructors;
    }

    /// <summary>
    /// Builds the instance with <paramref name="constructor"/>, or, when the class has several public constructors and
    /// none is marked <c>[TestConstructor]</c>, with the first one the row's values fit.
    /// </summary>
    private static bool HasIdenticalClosedSignature(IMethodSymbol constructor)
        => constructor.ContainingType.InstanceConstructors
            .Where(static c => c.DeclaredAccessibility == Accessibility.Public)
            .Any(other => !SymbolEqualityComparer.Default.Equals(other, constructor)
                && other.Parameters.Length == constructor.Parameters.Length
                && other.Parameters.Zip(constructor.Parameters, static (a, b) => SymbolEqualityComparer.Default.Equals(a.Type, b.Type) && a.RefKind == b.RefKind).All(static same => same));

    private static void GenerateConstructorSelectionBody(CodeWriter writer, string className, IMethodSymbol constructor, string? requiredConstructorCache = null,
        bool dispatch = true)
    {
        var candidates = GetRowDispatchConstructors(constructor.ContainingType);
        if (!dispatch || candidates is null)
        {
            // With dispatch candidates, each constructor's cache is named by its ordinal among them.
            var index = candidates is null ? -1 : Array.FindIndex(candidates, c => SymbolEqualityComparer.Default.Equals(c, constructor));
            var cache = requiredConstructorCache is null ? null
                : index >= 0 ? (NeedsConstructorCache(constructor.ContainingType, constructor, candidates!) ? $"{requiredConstructorCache}_{index.ToString(CultureInfo.InvariantCulture)}" : null)
                : requiredConstructorCache;
            GenerateTypedConstructorCallBody(writer, className, constructor, cache, forceCache: cache is not null && HasIdenticalClosedSignature(constructor));
            return;
        }

        // Exact fits first, then fits through the binder's conversions, as reflection mode selects (ConstructorRowInference).
        foreach (var exact in new[] { "true", "false" })
        {
            for (var k = 0; k < candidates.Length; k++)
            {
                var candidate = candidates[k];
                var parameters = candidate.Parameters;
                var requiredCount = 0;
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (!parameters[i].IsOptional && !parameters[i].IsParams)
                    {
                        requiredCount = i + 1;
                    }
                }

                var collectsTrailing = parameters.Length > 0 && parameters[parameters.Length - 1].CollectsTrailingArguments();
                var types = string.Join(", ", parameters.Select(static p => $"typeof({p.Type.GloballyQualified()})"));
                // Parameters whose declared type mentions a class type parameter keep the implicit rule in the binder
                // pass, so the closed choice agrees with the constructor that inferred the class types.
                var declared = candidate.OriginalDefinition.Parameters;
                var inferredFromRow = declared.Any(static p => CodeGenerationHelpers.ContainsTypeParameter(p.Type))
                    ? $", new bool[] {{ {string.Join(", ", declared.Select(static p => CodeGenerationHelpers.ContainsTypeParameter(p.Type) ? "true" : "false"))} }}"
                    : ", null";
                writer.AppendLine($"if (global::TUnit.Core.Helpers.ConstructorSelector.Fits(args, {requiredCount.ToString(CultureInfo.InvariantCulture)}, {(collectsTrailing ? "true" : "false")}, {exact}, new global::System.Type[] {{ {types} }}{inferredFromRow}))");
                writer.AppendLine("{");
                writer.Indent();
                var cache = requiredConstructorCache is not null && NeedsConstructorCache(constructor.ContainingType, candidate, candidates)
                    ? $"{requiredConstructorCache}_{k.ToString(CultureInfo.InvariantCulture)}"
                    : null;
                GenerateTypedConstructorCallBody(writer, className, candidate, cache, forceCache: cache is not null);
                writer.Unindent();
                writer.AppendLine("}");
            }
        }

        // No constructor fits by either pass: use the row-free constructor, as before rows chose one, so a row the fit
        // check cannot model still reaches a binder that may accept it (or fails with the binder's own message).
        var fallbackIndex = Array.FindIndex(candidates, c => SymbolEqualityComparer.Default.Equals(c, constructor));
        var fallbackCache = requiredConstructorCache is not null && fallbackIndex >= 0 && NeedsConstructorCache(constructor.ContainingType, constructor, candidates)
            ? $"{requiredConstructorCache}_{fallbackIndex.ToString(CultureInfo.InvariantCulture)}"
            : null;
        // Its own block, so its locals do not clash with the candidates' blocks. A row with a value count that
        // constructor cannot take fails instead of losing values.
        var fallbackRequired = 0;
        for (var i = 0; i < constructor.Parameters.Length; i++)
        {
            if (!constructor.Parameters[i].IsOptional && !constructor.Parameters[i].IsParams)
            {
                fallbackRequired = i + 1;
            }
        }

        var fallbackCollects = constructor.Parameters.Length > 0 && constructor.Parameters[constructor.Parameters.Length - 1].CollectsTrailingArguments();
        // A trailing collection takes any number of trailing values (ConstructorRowInference.FitsCount).
        var countCheck = fallbackCollects
            ? $"args.Length >= {fallbackRequired.ToString(CultureInfo.InvariantCulture)}"
            : $"args.Length >= {fallbackRequired.ToString(CultureInfo.InvariantCulture)} && args.Length <= {constructor.Parameters.Length.ToString(CultureInfo.InvariantCulture)}";
        writer.AppendLine($"if ({countCheck})");
        writer.AppendLine("{");
        writer.Indent();
        GenerateTypedConstructorCallBody(writer, className, constructor, fallbackCache, forceCache: fallbackCache is not null);
        writer.Unindent();
        writer.AppendLine("}");
        writer.AppendLine($"throw new global::System.InvalidOperationException($\"The class data row with {{args.Length}} value(s) fits no public constructor of {constructor.ContainingType.Name}. Mark the intended constructor with [TestConstructor] or change the row to match one.\");");
    }

    private static void GenerateTypedConstructorCallBody(CodeWriter writer, string className, IMethodSymbol constructor, string? requiredConstructorCache = null, bool forceCache = false)
    {
        // Constructors that promise to initialize required members must retain their values.
        var setsRequiredMembers = constructor.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute");
        var requiredProperties = setsRequiredMembers
            ? []
            : RequiredPropertyHelper.GetAllRequiredProperties(constructor.ContainingType).ToArray();

        var requiredFields = setsRequiredMembers
            ? []
            : RequiredPropertyHelper.GetAllRequiredFields(constructor.ContainingType).ToArray();

        if (constructor.Parameters.Length == 0 && !requiredProperties.Any() && !requiredFields.Any())
        {
            writer.AppendLine($"return new {className}();");
        }
        else
        {
            var useCachedConstructor = requiredConstructorCache != null && (forceCache || requiredProperties.Any() || requiredFields.Any());
            // Preserve an explicitly supplied trailing array, while packing loose row values.
            var parameters = constructor.Parameters.ToArray();
            var arguments = TupleArgumentHelper.GenerateArgumentAccessWithParams(parameters, "args", "args.Length");
            var collectsTrailing = parameters.Length > 0 && parameters[parameters.Length - 1].CollectsTrailingArguments();
            for (var i = 0; i < parameters.Length - (collectsTrailing ? 1 : 0); i++)
            {
                // Runtime class rows can omit optional parameters, as statically bound rows can.
                if (TupleArgumentHelper.TryFormatDefaultValue(parameters[i], out var defaultValue))
                {
                    arguments[i] = arguments[i] with { Expression = $"(args.Length > {i.ToString(CultureInfo.InvariantCulture)} ? {arguments[i].Expression} : {defaultValue})" };
                }
            }
            if (collectsTrailing)
            {
                var singleValueArguments = TupleArgumentHelper.GenerateArgumentAccessWithParams(parameters, "args", parameters.Length);
                var trailingArgument = arguments[arguments.Count - 1];
                var trailingExpression = $"(args.Length == {parameters.Length.ToString(CultureInfo.InvariantCulture)} ? {singleValueArguments[singleValueArguments.Count - 1].Expression} : {trailingArgument.Expression})";
                var lastParameter = parameters[parameters.Length - 1];
                if (!lastParameter.IsParams && lastParameter.HasExplicitDefaultValue)
                {
                    // Runtime class rows can omit an optional plain array just like statically bound rows.
                    trailingExpression = $"(args.Length < {parameters.Length.ToString(CultureInfo.InvariantCulture)} ? default({lastParameter.Type.GloballyQualified()}) : {trailingExpression})";
                }
                arguments[arguments.Count - 1] = new InvocationArgument(trailingExpression);
            }
            // Class rows can omit optional parameters even when the closed generic class is
            // inferred from method data. Preserve their declared defaults before indexing the row.
            for (var i = 0; i < parameters.Length; i++)
            {
                if (!parameters[i].CollectsTrailingArguments()
                    && TupleArgumentHelper.TryFormatDefaultValue(parameters[i], out var defaultExpression))
                {
                    arguments[i] = new InvocationArgument($"(args.Length > {i.ToString(CultureInfo.InvariantCulture)} ? {arguments[i].Expression} : {defaultExpression})");
                }
            }
            if (!useCachedConstructor && parameters.Any(static parameter => parameter.RefKind != RefKind.None))
            {
                // By-reference arguments need assignable locals. Evaluate all conversions in
                // parameter order before invoking the constructor, as a direct call would.
                for (var i = 0; i < parameters.Length; i++)
                {
                    var refKind = parameters[i].RefKind;
                    var localName = $"__constructorArgument_{i.ToString(CultureInfo.InvariantCulture)}";
                    writer.AppendLine($"var {localName} = {arguments[i].Expression};");
                    var modifier = refKind == RefKind.None ? "" : refKind == RefKind.Out ? "out " : refKind == RefKind.Ref ? "ref " : "in ";
                    arguments[i] = arguments[i] with { Expression = $"{modifier}{localName}" };
                }
            }

            writer.Append(useCachedConstructor
                ? $"return ({className}){requiredConstructorCache}!.Invoke(new object?[] {{ "
                : $"return new {className}(");
            writer.Append(string.Join(", ", arguments));

            writer.Append(useCachedConstructor ? " })" : ")");

            // Satisfy required properties and fields unless the constructor initializes them.
            if (!useCachedConstructor && (requiredProperties.Any() || requiredFields.Any()))
            {
                writer.AppendLine();
                writer.AppendLine("{");
                writer.Indent();

                foreach (var property in requiredProperties)
                {
                    var defaultValue = RequiredPropertyHelper.GetDefaultValueForType(property.Type);
                    writer.AppendLine($"{property.Name} = {defaultValue},");
                }

                foreach (var field in requiredFields)
                {
                    var defaultValue = RequiredPropertyHelper.GetDefaultValueForType(field.Type);
                    writer.AppendLine($"@{field.Name} = {defaultValue},");
                }

                writer.Unindent();
                writer.Append("}");
            }

            writer.AppendLine(";");
        }
    }

    private static void GenerateGenericInstanceFactory(CodeWriter writer, INamedTypeSymbol genericType)
    {
        writer.AppendLine("InstanceFactory = static (typeArgs, args) =>");
        writer.AppendLine("{");
        writer.Indent();

        // Get the open generic type
        writer.AppendLine($"var openGenericType = typeof({genericType.OriginalDefinition.GloballyQualified()});");
        writer.AppendLine();

        // Create the closed generic type
        writer.AppendLine("var closedGenericType = global::TUnit.Core.Helpers.GenericTypeHelper.MakeGenericTypeSafe(openGenericType, typeArgs);");
        writer.AppendLine();

        // Check for constructor parameters
        var constructor = GetPrimaryConstructor(genericType);
        if (constructor is { Parameters.Length: > 0 })
        {
            writer.AppendLine("// Create instance with constructor arguments");
            writer.AppendLine("return global::System.Activator.CreateInstance(closedGenericType, args);");
        }
        else
        {
            writer.AppendLine("// Create instance with parameterless constructor");
            writer.AppendLine("var instance = global::System.Activator.CreateInstance(closedGenericType);");

            // Check for required properties
            var requiredProperties = RequiredPropertyHelper.GetAllRequiredProperties(genericType);
            if (requiredProperties.Any())
            {
                writer.AppendLine();
                writer.AppendLine("// Set required properties");
                foreach (var property in requiredProperties)
                {
                    var defaultValue = RequiredPropertyHelper.GetDefaultValueForType(property.Type);
                    writer.AppendLine($"closedGenericType.GetProperty(\"{property.Name}\")?.SetValue(instance, {defaultValue});");
                }
            }

            writer.AppendLine("return instance!;");
        }

        writer.Unindent();
        writer.AppendLine("},");
    }
}

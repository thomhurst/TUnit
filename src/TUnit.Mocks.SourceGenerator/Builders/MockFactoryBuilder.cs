using System.Globalization;
using TUnit.Mocks.SourceGenerator.Models;

namespace TUnit.Mocks.SourceGenerator.Builders;

internal static class MockFactoryBuilder
{
    public static void BuildInto(CodeWriter writer, MockTypeModel model)
    {
        var safeName = MockImplBuilder.GetCompositeShortSafeName(model);

        if (model.IsWrapMock)
        {
            BuildWrapFactory(writer, model, safeName);
        }
        else if (model.IsPartialMock)
        {
            BuildPartialFactory(writer, model, safeName);
        }
        else
        {
            BuildInterfaceFactory(writer, model, safeName);
        }
    }

    private static void BuildInterfaceFactory(CodeWriter writer, MockTypeModel model, string safeName)
    {
        var mockableType = MockImplBuilder.GetMockableTypeName(model);
        var factoryClassName = $"{safeName}MockFactory";
        var implTypeName = MockImplBuilder.GetGeneratedTypeName($"{safeName}MockImpl", model);
        var wrapperTypeName = MockImplBuilder.GetGeneratedTypeName($"{safeName}Mock", model);

        using (writer.Block($"internal static class {factoryClassName}"))
        {
            writer.AppendLine("[global::System.Runtime.CompilerServices.ModuleInitializer]");
            using (writer.Block("internal static void Register()"))
            {
                if (model.AdditionalInterfaceNames.Length > 0)
                {
                    // Register as multi-interface factory with compound key
                    writer.AppendLine($"global::TUnit.Mocks.MockRegistry.RegisterMultiFactory({GetMultiKeyExpression(model)}, Create);");
                }
                else if (model.TypeParameters.Length > 0)
                {
                    var wrapperTypeExpr = MockWrapperTypeBuilder.CanGenerateWrapper(model)
                        ? GetOpenGeneratedTypeOfExpression($"{safeName}Mock", model)
                        : "null";

                    writer.AppendLine($"global::TUnit.Mocks.MockRegistry.RegisterOpenGenericFactory(");
                    writer.AppendLine($"    typeof({MockImplBuilder.GetOpenGenericTypeOfExpression(model)}),");
                    writer.AppendLine($"    {GetOpenGeneratedTypeOfExpression($"{safeName}MockImpl", model)},");
                    writer.AppendLine($"    {wrapperTypeExpr});");
                }
                else
                {
                    writer.AppendLine($"global::TUnit.Mocks.MockRegistry.RegisterFactory<{mockableType}>(Create);");
                }
            }
            writer.AppendLine();

            if (model.AdditionalInterfaceNames.Length > 0)
            {
                EmitSecondaryInterfaceMapFields(writer, model);
            }

            {
                var typeParams = MockImplBuilder.GetTypeParameterDeclarationList(model);
                var constraints = MockImplBuilder.GetConstraintClauses(model);
                using (writer.Block($"internal static global::TUnit.Mocks.Mock<{mockableType}> CreateAutoMock{typeParams}(global::TUnit.Mocks.MockBehavior behavior){constraints}"))
                {
                    EmitCreateInterfaceMockBody(writer, model, mockableType, implTypeName, wrapperTypeName);
                }
                writer.AppendLine();
            }

            if (model.TypeParameters.Length == 0 || model.AdditionalInterfaceNames.Length > 0)
            {
                using (writer.Block($"internal static global::TUnit.Mocks.Mock<{mockableType}> Create(global::TUnit.Mocks.MockBehavior behavior, object[] constructorArgs)"))
                {
                    writer.AppendLine($"if (constructorArgs.Length > 0) throw new global::System.ArgumentException($\"Interface mock '{mockableType}' does not support constructor arguments, but {{constructorArgs.Length}} were provided.\");");
                    EmitCreateInterfaceMockBody(writer, model, mockableType, implTypeName, wrapperTypeName);
                }
            }
        }
    }

    /// <summary>Compound registry key expression for multi-type mocks — must match
    /// <c>Mock.GetMultiKey</c> ("T1.FullName|T2.FullName|...").</summary>
    private static string GetMultiKeyExpression(MockTypeModel model)
    {
        var allTypes = new[] { model.FullyQualifiedName }
            .Concat(model.AdditionalInterfaceNames)
            .Select(t => $"typeof({t}).FullName");
        return "string.Join(\"|\", new[] { " + string.Join(", ", allTypes) + " })";
    }

    private static string GetOpenGeneratedTypeOfExpression(string baseName, MockTypeModel model)
    {
        if (model.TypeParameters.Length == 0)
            return $"typeof({baseName})";

        return $"typeof({baseName}<{new string(',', model.TypeParameters.Length - 1)}>)";
    }

    /// <summary>
    /// Emits one static readonly field per additional-interface member-ID map, so mock creation
    /// registers a shared array instead of allocating a new one each time. Call at factory class
    /// level when <see cref="MockTypeModel.AdditionalInterfaceNames"/> is non-empty.
    /// </summary>
    private static void EmitSecondaryInterfaceMapFields(CodeWriter writer, MockTypeModel model)
    {
        for (int i = 0; i < model.AdditionalInterfaceNames.Length; i++)
        {
            var map = GetSecondaryMap(model, i);
            var arrayExpr = map.Length == 0
                ? "global::System.Array.Empty<int>()"
                : $"new int[] {{ {string.Join(", ", map.Select(id => id.ToString(CultureInfo.InvariantCulture)))} }}";
            writer.AppendLine($"private static readonly int[] _secondaryMap{i.ToString(CultureInfo.InvariantCulture)} = {arrayExpr};");
        }
        writer.AppendLine();
    }

    /// <summary>
    /// Registers the standalone→union member-ID map for each additional interface of a
    /// multi-type mock, so the shared per-(T1, Tn) setup extensions can translate their local
    /// ordinals to this combo's union IDs at runtime. No-op for single-type mocks.
    /// </summary>
    private static void EmitSecondaryInterfaceRegistrations(CodeWriter writer, MockTypeModel model)
    {
        for (int i = 0; i < model.AdditionalInterfaceNames.Length; i++)
        {
            writer.AppendLine($"engine.RegisterSecondaryInterface(typeof({model.AdditionalInterfaceNames[i]}), _secondaryMap{i.ToString(CultureInfo.InvariantCulture)});");
        }
    }

    private static EquatableArray<int> GetSecondaryMap(MockTypeModel model, int index)
        => index < model.SecondaryMemberIdMaps.Length
            ? model.SecondaryMemberIdMaps[index]
            : EquatableArray<int>.Empty;

    private static void EmitCreateInterfaceMockBody(CodeWriter writer, MockTypeModel model, string mockableType, string implTypeName, string wrapperTypeName)
    {
        writer.AppendLine($"var engine = new global::TUnit.Mocks.MockEngine<{mockableType}>(behavior);");
        EmitSecondaryInterfaceRegistrations(writer, model);
        writer.AppendLine($"var impl = new {implTypeName}(engine);");
        writer.AppendLine("engine.Raisable = impl;");
        if (MockWrapperTypeBuilder.CanGenerateWrapper(model))
        {
            writer.AppendLine($"var mock = new {wrapperTypeName}(impl, engine);");
        }
        else
        {
            writer.AppendLine($"var mock = new global::TUnit.Mocks.Mock<{mockableType}>(impl, engine);");
        }
        writer.AppendLine("return mock;");
    }

    private static void BuildWrapFactory(CodeWriter writer, MockTypeModel model, string safeName)
    {
        using (writer.Block($"file static class {safeName}WrapMockFactory"))
        {
            writer.AppendLine("[global::System.Runtime.CompilerServices.ModuleInitializer]");
            using (writer.Block("internal static void Register()"))
            {
                writer.AppendLine($"global::TUnit.Mocks.MockRegistry.RegisterWrapFactory<{model.FullyQualifiedName}>(Create);");
            }
            writer.AppendLine();

            using (writer.Block($"private static global::TUnit.Mocks.Mock<{model.FullyQualifiedName}> Create(global::TUnit.Mocks.MockBehavior behavior, {model.FullyQualifiedName} instance)"))
            {
                writer.AppendLine($"var engine = new global::TUnit.Mocks.MockEngine<{model.FullyQualifiedName}>(behavior);");
                writer.AppendLine("engine.IsWrapMock = true;");
                EmitObjectMethodMemberIds(writer, model);
                EmitConstructionScope(writer, model, safeName, () =>
                {
                    writer.AppendLine($"var impl = new {safeName}WrapMockImpl(engine, instance);");
                    writer.AppendLine("engine.Raisable = impl;");
                    writer.AppendLine($"var mock = new global::TUnit.Mocks.Mock<{model.FullyQualifiedName}>(impl, engine);");
                    writer.AppendLine("return mock;");
                });
            }
        }
    }

    private static void BuildPartialFactory(CodeWriter writer, MockTypeModel model, string safeName)
    {
        using (writer.Block($"file static class {safeName}PartialMockFactory"))
        {
            writer.AppendLine("[global::System.Runtime.CompilerServices.ModuleInitializer]");
            using (writer.Block("internal static void Register()"))
            {
                if (model.AdditionalInterfaceNames.Length > 0)
                {
                    // Multi-type partial mock (Mock.Of<Class, IExtra>()): register under the
                    // compound key only — RegisterFactory<T1> here would clash with the
                    // single-type model's factory for the same class.
                    writer.AppendLine($"global::TUnit.Mocks.MockRegistry.RegisterMultiFactory({GetMultiKeyExpression(model)}, Create);");
                }
                else
                {
                    writer.AppendLine($"global::TUnit.Mocks.MockRegistry.RegisterFactory<{model.FullyQualifiedName}>(Create);");
                }
            }
            writer.AppendLine();

            if (model.AdditionalInterfaceNames.Length > 0)
            {
                EmitSecondaryInterfaceMapFields(writer, model);
            }

            using (writer.Block($"private static global::TUnit.Mocks.Mock<{model.FullyQualifiedName}> Create(global::TUnit.Mocks.MockBehavior behavior, object[] constructorArgs)"))
            {
                writer.AppendLine($"var engine = new global::TUnit.Mocks.MockEngine<{model.FullyQualifiedName}>(behavior);");
                EmitSecondaryInterfaceRegistrations(writer, model);
                EmitObjectMethodMemberIds(writer, model);

                EmitConstructionScope(writer, model, safeName, () =>
                {
                    GenerateConstructorDispatch(writer, model, safeName);

                    writer.AppendLine("engine.Raisable = impl;");
                    writer.AppendLine($"var mock = new global::TUnit.Mocks.Mock<{model.FullyQualifiedName}>(impl, engine);");
                    writer.AppendLine("return mock;");
                });
            }
        }
    }

    /// <summary>
    /// Tells the engine which members override <c>Equals(object)</c> / <c>GetHashCode()</c> / <c>ToString()</c>,
    /// so they keep their base implementation when <c>PassThrough</c> is false. No-op when the class overrides none.
    /// </summary>
    private static void EmitObjectMethodMemberIds(CodeWriter writer, MockTypeModel model)
    {
        var ids = model.Methods.Where(m => m.IsObjectMethodOverride)
            .Select(m => m.MemberId.ToString(CultureInfo.InvariantCulture))
            .ToArray();
        if (ids.Length > 0)
        {
            writer.AppendLine($"engine.ObjectMethodMemberIds = new int[] {{ {string.Join(", ", ids)} }};");
        }
    }

    private static void EmitConstructionScope(CodeWriter writer, MockTypeModel model, string safeName, Action construct)
    {
        var context = MockImplBuilder.GetConstructionContextName(model, safeName);
        writer.AppendLine($"var previousEngine = {context}.Engine;");
        writer.AppendLine($"{context}.Engine = engine;");
        if (model.IsWrapMock)
        {
            writer.AppendLine($"var previousInstance = {context}.WrappedInstance;");
            writer.AppendLine($"{context}.WrappedInstance = instance;");
        }
        using (writer.Block("try"))
        {
            construct();
        }
        using (writer.Block("finally"))
        {
            writer.AppendLine($"{context}.Engine = previousEngine;");
            if (model.IsWrapMock)
            {
                writer.AppendLine($"{context}.WrappedInstance = previousInstance;");
            }
        }
    }

    private static void GenerateConstructorDispatch(CodeWriter writer, MockTypeModel model, string safeName)
    {
        if (model.Constructors.Length == 0)
        {
            // No explicit constructors - just use parameterless
            writer.AppendLine($"var impl = new {safeName}MockImpl(engine);");
            return;
        }

        // Check if there's a parameterless constructor
        var hasParameterless = model.Constructors.Any(c => c.Parameters.Length == 0);

        // Sort constructors by parameter count for dispatch
        var orderedCtors = model.Constructors
            .OrderBy(c => c.Parameters.Length)
            .ToList();

        // If there's only a parameterless constructor, simple case
        if (orderedCtors.Count == 1 && hasParameterless)
        {
            writer.AppendLine($"var impl = new {safeName}MockImpl(engine);");
            return;
        }

        // Generate dispatch logic based on constructorArgs length and types
        writer.AppendLine($"{safeName}MockImpl impl;");

        // Group constructors by arity to handle same-arity overloads
        var arityGroups = orderedCtors.GroupBy(c => c.Parameters.Length).OrderBy(g => g.Key).ToList();

        bool first = true;
        foreach (var group in arityGroups)
        {
            var keyword = first ? "if" : "else if";
            first = false;

            var ctorsInGroup = group.ToList();

            if (group.Key == 0)
            {
                using (writer.Block($"{keyword} (constructorArgs.Length == 0)"))
                {
                    writer.AppendLine($"impl = new {safeName}MockImpl(engine);");
                }
            }
            else
            {
                // Type-check dispatch — handles both single and multiple constructors at this arity
                using (writer.Block($"{keyword} (constructorArgs.Length == {group.Key.ToString(CultureInfo.InvariantCulture)})"))
                {
                    bool innerFirst = true;
                    foreach (var ctor in ctorsInGroup)
                    {
                        var innerKeyword = innerFirst ? "if" : "else if";
                        innerFirst = false;

                        // Build type-check conditions for each parameter.
                        // Anything that can hold null (reference types, and Nullable<T>) accepts
                        // null via (arg is null or Type); non-nullable value types use (arg is Type).
                        var typeChecks = new List<string>();
                        var castArgs = new List<string>();
                        for (int i = 0; i < ctor.Parameters.Length; i++)
                        {
                            var p = ctor.Parameters[i];
                            var patternType = StripNullableAnnotation(p.FullyQualifiedType);
                            // A trailing '?' on a value type means Nullable<T>, which boxes to
                            // either null or a boxed T — so match the underlying type and null.
                            var acceptsNull = !p.IsValueType || patternType.Length != p.FullyQualifiedType.Length;
                            typeChecks.Add(acceptsNull
                                ? $"(constructorArgs[{i.ToString(CultureInfo.InvariantCulture)}] is null or {patternType})"
                                : $"constructorArgs[{i.ToString(CultureInfo.InvariantCulture)}] is {patternType}");
                            castArgs.Add($"({p.FullyQualifiedType})constructorArgs[{i.ToString(CultureInfo.InvariantCulture)}]");
                        }
                        var condition = string.Join(" && ", typeChecks);
                        var argList = string.Join(", ", castArgs);

                        using (writer.Block($"{innerKeyword} ({condition})"))
                        {
                            writer.AppendLine($"impl = new {safeName}MockImpl(engine, {argList});");
                        }
                    }

                    using (writer.Block("else"))
                    {
                        writer.AppendLine($"throw new global::System.ArgumentException($\"No matching constructor found for type '{model.FullyQualifiedName}' with the provided argument types.\");");
                    }
                }
            }
        }

        using (writer.Block("else"))
        {
            writer.AppendLine($"throw new global::System.ArgumentException($\"No matching constructor found for type '{model.FullyQualifiedName}' with {{constructorArgs.Length}} argument(s).\");");
        }
    }

    /// <summary>
    /// Removes a single trailing <c>?</c> from a fully qualified type name. A nullable type is
    /// never legal as the type of an <c>is</c> pattern (CS8116) — neither the annotated reference
    /// form (<c>Uri?</c>) nor <c>Nullable&lt;T&gt;</c> (<c>int?</c>) — so constructor dispatch must
    /// test against the underlying type. See issue #6492.
    /// </summary>
    private static string StripNullableAnnotation(string fullyQualifiedType)
        => fullyQualifiedType.EndsWith("?", StringComparison.Ordinal)
            ? fullyQualifiedType.Substring(0, fullyQualifiedType.Length - 1)
            : fullyQualifiedType;
}

using System;
using System.Linq;
using TUnit.Mocks.SourceGenerator.Models;

namespace TUnit.Mocks.SourceGenerator.Builders;

internal static class MockStaticExtensionBuilder
{
    public static string Build(MockTypeModel model)
    {
        if (model.HasStaticAbstractMembers)
        {
            return BuildCore(model, (writer, mockableType, visibility) => WriteMockOfMethods(writer, model, mockableType, visibility));
        }

        if (!MockWrapperTypeBuilder.CanGenerateWrapper(model))
            return string.Empty;

        var shortName = MockImplBuilder.GetCompositeShortSafeName(model);
        var globalPrefix = MockImplBuilder.GetGlobalMockNamespacePrefix(model);

        return BuildCore(model, (writer, mockableType, visibility) =>
        {
            var generatedMockType = $"{globalPrefix}{MockImplBuilder.GetGeneratedTypeName($"{shortName}Mock", model)}";
            var factoryType = $"{globalPrefix}{shortName}MockFactory";
            var typeArguments = MockImplBuilder.GetTypeParameterList(model);
            var wrote = false;

            if (!HasExistingOverload(model, NoParameters, withBehavior: false))
            {
                using (writer.Block($"{visibility} static {generatedMockType} Mock()"))
                {
                    writer.AppendLine($"return ({generatedMockType}){factoryType}.CreateAutoMock{typeArguments}(global::TUnit.Mocks.Mock.DefaultBehavior);");
                }

                wrote = true;
            }

            if (!HasExistingOverload(model, NoParameters, withBehavior: true))
            {
                AppendSeparator(writer, wrote);

                using (writer.Block($"{visibility} static {generatedMockType} Mock(global::TUnit.Mocks.MockBehavior behavior)"))
                {
                    writer.AppendLine($"return ({generatedMockType}){factoryType}.CreateAutoMock{typeArguments}(behavior);");
                }

                wrote = true;
            }

            return wrote;
        });
    }

    // No CanGenerateWrapper check — that guard gates interface-specific wrapper type
    // generation (e.g. static abstract members, indexers). Class mocks always return
    // Mock<T> and don't need a wrapper type.
    public static string BuildForPartialMock(MockTypeModel model)
    {
        return BuildCore(model, (writer, mockableType, visibility) =>
        {
            var wrote = WriteMockOfMethods(writer, model, mockableType, visibility);

            foreach (var ctor in model.Constructors)
            {
                if (ctor.Parameters.Length == 0)
                    continue;

                // Skip constructors with ref struct, ref, or out parameters — they can't be passed through params object[]
                if (ctor.Parameters.Any(p => p.IsRefStruct || p.Direction is ParameterDirection.Ref or ParameterDirection.Out))
                    continue;

                var parameterListWithoutBehavior = string.Join(", ", ctor.Parameters.Select(FormatParameter));
                var parameterListWithBehavior = string.Join(", ",
                    ctor.Parameters.Select(FormatParameter).Append("global::TUnit.Mocks.MockBehavior behavior"));

                var argList = string.Join(", ",
                    ctor.Parameters.Select(p => p.Name));
                var overloadVisibility = ctor.HasPubliclyAccessibleParameterTypes ? visibility : "internal";
                var parameterKeys = ctor.Parameters.Select(p => (p.Direction, p.FullyQualifiedType));

                if (!HasExistingOverload(model, parameterKeys, withBehavior: false))
                {
                    AppendSeparator(writer, wrote);

                    using (writer.Block($"{overloadVisibility} static global::TUnit.Mocks.Mock<{mockableType}> Mock({parameterListWithoutBehavior})"))
                    {
                        writer.AppendLine($"return global::TUnit.Mocks.Mock.Of<{mockableType}>({argList});");
                    }

                    wrote = true;
                }

                if (!HasExistingOverload(model, parameterKeys, withBehavior: true))
                {
                    AppendSeparator(writer, wrote);

                    using (writer.Block($"{overloadVisibility} static global::TUnit.Mocks.Mock<{mockableType}> Mock({parameterListWithBehavior})"))
                    {
                        writer.AppendLine($"return global::TUnit.Mocks.Mock.Of<{mockableType}>(behavior, {argList});");
                    }

                    wrote = true;
                }
            }

            return wrote;
        });
    }

    /// <summary>
    /// Identifies one <c>T.Mock(...)</c> overload: the parameter directions and fully qualified
    /// types (as <see cref="MockParameterModel.FullyQualifiedType"/> spells them) of the mocked
    /// type's constructor it forwards to, and whether a trailing <c>MockBehavior</c> follows.
    /// </summary>
    public static string GetOverloadKey(
        System.Collections.Generic.IEnumerable<(ParameterDirection Direction, string FullyQualifiedType)> parameters,
        bool withBehavior)
    {
        var key = string.Join(", ", parameters.Select(p => p.Direction + ":" + p.FullyQualifiedType));
        return withBehavior ? key + " +behavior" : key;
    }

    private static readonly (ParameterDirection Direction, string FullyQualifiedType)[] NoParameters = [];

    private static bool HasExistingOverload(
        MockTypeModel model,
        System.Collections.Generic.IEnumerable<(ParameterDirection Direction, string FullyQualifiedType)> parameters,
        bool withBehavior)
        => model.ExistingStaticExtensionOverloads.Length > 0
           && model.ExistingStaticExtensionOverloads.AsImmutableArray().Contains(GetOverloadKey(parameters, withBehavior));

    private static void AppendSeparator(CodeWriter writer, bool wroteBefore)
    {
        if (wroteBefore)
            writer.AppendLine();
    }

    private static bool WriteMockOfMethods(CodeWriter writer, MockTypeModel model, string mockableType, string visibility)
    {
        var wrote = false;

        if (!HasExistingOverload(model, NoParameters, withBehavior: false))
        {
            using (writer.Block($"{visibility} static global::TUnit.Mocks.Mock<{mockableType}> Mock()"))
            {
                writer.AppendLine($"return global::TUnit.Mocks.Mock.Of<{mockableType}>();");
            }

            wrote = true;
        }

        if (!HasExistingOverload(model, NoParameters, withBehavior: true))
        {
            AppendSeparator(writer, wrote);

            using (writer.Block($"{visibility} static global::TUnit.Mocks.Mock<{mockableType}> Mock(global::TUnit.Mocks.MockBehavior behavior)"))
            {
                writer.AppendLine($"return global::TUnit.Mocks.Mock.Of<{mockableType}>(behavior);");
            }

            wrote = true;
        }

        return wrote;
    }

    /// <summary>
    /// Writes the extension class around <paramref name="writeBody"/>, which returns whether it
    /// wrote any member. When an existing extension already declares every overload, nothing is
    /// emitted.
    /// </summary>
    private static string BuildCore(MockTypeModel model, Func<CodeWriter, string, string, bool> writeBody)
    {
        var writer = new CodeWriter();
        var wrote = false;
        var extensionClassName = MockImplBuilder.GetCompositeSafeName(model);
        var mockableType = MockImplBuilder.GetMockableTypeName(model);

        writer.AppendLine("// <auto-generated/>");
        writer.AppendLine("#pragma warning disable");
        writer.AppendLine("#nullable enable");
        writer.AppendLine();

        using (writer.Block("namespace TUnit.Mocks"))
        {
            using (writer.Block($"{model.Visibility} static class {extensionClassName}_MockStaticExtension"))
            {
                var typeParams = MockImplBuilder.GetTypeParameterDeclarationList(model);
                var constraints = MockImplBuilder.GetConstraintClauses(model);
                using (writer.Block($"extension{typeParams}({model.FullyQualifiedName} _){constraints}"))
                {
                    wrote = writeBody(writer, mockableType, model.Visibility);
                }
            }
        }

        return wrote ? writer.ToString() : string.Empty;
    }

    private static string FormatParameter(MockParameterModel p)
    {
        var prefix = p.Direction == ParameterDirection.In_Readonly ? "in " : "";
        return $"{prefix}{p.FullyQualifiedType} {p.Name}";
    }
}

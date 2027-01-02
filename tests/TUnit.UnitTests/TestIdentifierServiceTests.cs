using TUnit.Core;
using TUnit.Engine.Building;
using TUnit.Engine.Services;

namespace TUnit.UnitTests;

public class TestIdentifierServiceTests
{
    [Test]
    public async Task Nested_Generic_Arrays_Match_Reflection_Parameter_Type_Formatting()
    {
        var openArrayParam = new ParameterMetadata(typeof(object))
        {
            Name = "matrix",
            TypeInfo = new ArrayType(new ArrayType(new GenericParameter(0, false, "T"), 2)),
            ReflectionInfo = null!,
        };
        var closedArrayParam = new ParameterMetadata(typeof(int[][,]))
        {
            Name = "matrix",
            TypeInfo = new ConcreteType(typeof(int[][,])),
            ReflectionInfo = null!,
        };

        var openId = TestIdentifierService.GenerateTestId(
            CreateMetadata([openArrayParam], testClassType: typeof(GenericFixture<int>)),
            CreateTestData());
        var closedId = TestIdentifierService.GenerateTestId(
            CreateMetadata([closedArrayParam], testClassType: typeof(GenericFixture<int>)),
            CreateTestData());

        await Assert.That(openId).IsEqualTo(closedId);
        await Assert.That(openId).Contains("(System.Int32[,][])");
    }

    [Test]
    public async Task Constructed_Generic_Parameter_Matches_Reflection_Type_Formatting()
    {
        var openListParam = new ParameterMetadata(typeof(object))
        {
            Name = "items",
            TypeInfo = new ConstructedGeneric(typeof(List<>), [new GenericParameter(0, false, "T")]),
            ReflectionInfo = null!,
        };
        var closedListParam = new ParameterMetadata(typeof(List<string>))
        {
            Name = "items",
            TypeInfo = new ConcreteType(typeof(List<string>)),
            ReflectionInfo = null!,
        };

        var openId = TestIdentifierService.GenerateTestId(
            CreateMetadata([openListParam], testClassType: typeof(GenericFixture<string>)),
            CreateTestData());
        var closedId = TestIdentifierService.GenerateTestId(
            CreateMetadata([closedListParam], testClassType: typeof(GenericFixture<string>)),
            CreateTestData());

        await Assert.That(openId).IsEqualTo(closedId);
        await Assert.That(openId).Contains("(System.Collections.Generic.List`1[System.String])");
    }

    [Test]
    public async Task ByRef_Generic_And_Concrete_Parameters_Format_With_Ampersand()
    {
        var openByRefParam = new ParameterMetadata(typeof(int).MakeByRefType())
        {
            Name = "value",
            TypeInfo = new GenericParameter(0, false, "T"),
            ReflectionInfo = null!,
        };
        var closedByRefParam = new ParameterMetadata(typeof(int).MakeByRefType())
        {
            Name = "value",
            TypeInfo = new ConcreteType(typeof(int).MakeByRefType()),
            ReflectionInfo = null!,
        };

        var openId = TestIdentifierService.GenerateTestId(
            CreateMetadata([openByRefParam], testClassType: typeof(GenericFixture<int>)),
            CreateTestData());
        var closedId = TestIdentifierService.GenerateTestId(
            CreateMetadata([closedByRefParam], testClassType: typeof(GenericFixture<int>)),
            CreateTestData());

        await Assert.That(openId).IsEqualTo(closedId);
        await Assert.That(openId).Contains("(System.Int32&)");
    }

    [Test]
    public async Task Distinct_Attribute_Indices_Produce_Distinct_Ids_Across_Generic_Method_Rows()
    {
        var genericParam = new ParameterMetadata(typeof(object))
        {
            Name = "value",
            TypeInfo = new GenericParameter(0, true, "T"),
            ReflectionInfo = null!,
        };

        var firstId = TestIdentifierService.GenerateTestId(
            CreateMetadata([genericParam], methodGenericCount: 1, methodTypeArgumentsIdentity: "<System.String>"),
            CreateTestData(methodDataSourceAttributeIndex: 1));
        var secondId = TestIdentifierService.GenerateTestId(
            CreateMetadata([genericParam], methodGenericCount: 1, methodTypeArgumentsIdentity: "<System.Int32>"),
            CreateTestData(methodDataSourceAttributeIndex: 2));

        await Assert.That(firstId).IsNotEqualTo(secondId);
        await Assert.That(firstId).Contains(".Method<System.String>(T).1.1.0");
        await Assert.That(secondId).Contains(".Method<System.Int32>(T).2.1.0");
    }

    private static TestMetadata<GenericFixture<int>> CreateMetadata(
        ParameterMetadata[] methodParameters,
        Type? testClassType = null,
        int methodGenericCount = 0,
        string? methodTypeArgumentsIdentity = null)
    {
        testClassType ??= typeof(GenericFixture<int>);
        var classMetadata = new ClassMetadata
        {
            Type = testClassType,
            TypeInfo = new ConcreteType(testClassType),
            Name = "GenericFixture",
            Namespace = typeof(TestIdentifierServiceTests).Namespace ?? string.Empty,
            Assembly = new AssemblyMetadata { Name = typeof(TestIdentifierServiceTests).Assembly.GetName().Name ?? string.Empty },
            Parent = null,
            Parameters = [],
            Properties = [],
        };

        return new TestMetadata<GenericFixture<int>>
        {
            TestClassType = testClassType,
            TestMethodName = "Method",
            TestName = "Method",
            FilePath = "Test.cs",
            LineNumber = 1,
            AttributeFactory = static () => [],
            MethodTypeArgumentsIdentity = methodTypeArgumentsIdentity,
            MethodMetadata = new MethodMetadata
            {
                Type = testClassType,
                TypeInfo = new ConcreteType(testClassType),
                Name = "Method",
                GenericTypeCount = methodGenericCount,
                ReturnType = typeof(Task),
                ReturnTypeInfo = new ConcreteType(typeof(Task)),
                Parameters = methodParameters,
                Class = classMetadata,
            },
            DataSources = [],
            ClassDataSources = [],
            PropertyDataSources = [],
        };
    }

    private static TestBuilder.TestData CreateTestData(
        Type[]? resolvedClassGenericArguments = null,
        int methodDataSourceAttributeIndex = 1) => new()
    {
        TestClassInstanceFactory = static () => Task.FromResult<object>(new GenericFixture<int>()),
        ClassDataSourceAttributeIndex = 1,
        ClassDataLoopIndex = 1,
        ClassData = [],
        MethodDataSourceAttributeIndex = methodDataSourceAttributeIndex,
        MethodDataLoopIndex = 1,
        MethodData = [],
        RepeatIndex = 0,
        ResolvedClassGenericArguments = resolvedClassGenericArguments ?? Type.EmptyTypes,
    };

    private sealed class GenericFixture<T>;
}

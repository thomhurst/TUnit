using TUnit.Core;

namespace TUnit.UnitTests;

public class TestEntryBuilderTests
{
    private static readonly ClassMetadata Metadata = new()
    {
        Type = typeof(object),
        TypeInfo = new ConcreteType(typeof(object)),
        Name = nameof(Object),
        Namespace = "System",
        Assembly = AssemblyMetadata.GetOrAdd(nameof(TestEntryBuilderTests), nameof(TestEntryBuilderTests)),
        Parameters = [],
        Properties = [],
        Parent = null,
    };

    private static TestEntryBuilder<object> Builder(Func<IDataSourceAttribute[]>? sources = null) =>
        new(Metadata, static (_, _) => new object(), static (_, _, _, _) => default, static _ => [], "main.cs", sources);

    // The generator calls these three factories with positional arguments, so their parameter
    // order is part of the contract between TUnit.Core and TUnit.Core.SourceGenerator. Six of the
    // eight parameters are int: reordering them would not break the build, it would silently move
    // line numbers into column numbers. Changing this list means changing
    // TestMetadataGenerator.WritePlainTestEntryFactoryCall and its snapshots as well.
    private static readonly string[] PlainFactoryParameterOrder =
    [
        "methodName", "fullyQualifiedName", "lineNumber", "methodIndex", "attributeGroupIndex",
        "startColumnNumber", "endLineNumber", "endColumnNumber"
    ];

    [Test]
    [Arguments(nameof(TestEntryBuilder<object>.CreateVoid))]
    [Arguments(nameof(TestEntryBuilder<object>.CreateTask))]
    [Arguments(nameof(TestEntryBuilder<object>.CreateValueTask))]
    public async Task PlainFactoryParameterOrderMatchesGeneratedCall(string factoryName)
    {
        var parameters = typeof(TestEntryBuilder<object>).GetMethod(factoryName)!.GetParameters();
        await Assert.That(string.Join(", ", parameters.Select(p => p.Name)))
            .IsEqualTo(string.Join(", ", PlainFactoryParameterOrder));
    }

    [Test]
    public async Task PlainEntriesMatchFactory()
    {
        var builder = Builder();
        await Check(builder.CreateVoid("M", "C.M", 1, 2, 3, 4, 5, 6), typeof(void));
        await Check(builder.CreateTask("M", "C.M", 1, 2, 3, 4, 5, 6), typeof(Task));
        await Check(builder.CreateValueTask("M", "C.M", 1, 2, 3, 4, 5, 6), typeof(ValueTask));
    }

    [Test]
    public async Task PlainAndFullEntriesCreateIndependentClassSources()
    {
        var builder = Builder(static () => [new ArgumentsAttribute(1)]);
        var plain = builder.CreateVoid("M", "C.M", 1, 2, 3, 4, 5, 6);
        var full = builder.Create("M", "C.M", 1, 2, 3, 4, 5, 6, repeatCount: 2);
        await Check(plain, typeof(void), classSources: plain.ClassDataSources);
        await Check(full, typeof(Task), classSources: full.ClassDataSources, repeatCount: 2);
        await Assert.That(plain.ClassDataSources).IsNotSameReferenceAs(full.ClassDataSources);
        await Assert.That(plain.ClassDataSources[0]).IsNotSameReferenceAs(full.ClassDataSources[0]);
    }

    [Test]
    public async Task FullEntrySupportsPartialFileAndCustomReturnType()
    {
        IDataSourceAttribute[] sources = [new ArgumentsAttribute(2)];
        var entry = Builder().Create("M", "C.M", 1, 2, 3, 4, 5, 6, returnType: typeof(Task<int>),
            testDataSources: sources, filePath: "partial.cs");
        await Check(entry, typeof(Task<int>), "partial.cs", methodSources: sources);
        await Assert.That(entry.TestDataSources).IsSameReferenceAs(sources);
    }

    // CreateData is also called with positional arguments only, by
    // TestMetadataGenerator.WriteDataTestEntryFactoryCall.
    [Test]
    public async Task DataFactoryParameterOrderMatchesGeneratedCall()
    {
        var parameters = typeof(TestEntryBuilder<object>).GetMethod(nameof(TestEntryBuilder<object>.CreateData))!.GetParameters();
        await Assert.That(string.Join(", ", parameters.Select(p => p.Name)))
            .IsEqualTo(string.Join(", ", [.. PlainFactoryParameterOrder, "returnType", "parameterSignature", "testDataSources"]));
    }

    [Test]
    public async Task DataEntryMatchesFactory()
    {
        IDataSourceAttribute first = new ArgumentsAttribute(1);
        IDataSourceAttribute second = new ArgumentsAttribute(2);
        var entry = Builder().CreateData("M", "C.M", 1, 2, 3, 4, 5, 6, TestEntryFactory.VoidReturnType, null, first, second);

        await Check(entry, typeof(void), methodSources: [first, second]);
        await Assert.That(entry.TestDataSources.Length).IsEqualTo(2);
        await Assert.That(entry.TestDataSources[0]).IsSameReferenceAs(first);
        await Assert.That(entry.TestDataSources[1]).IsSameReferenceAs(second);
    }

    [Test]
    public async Task DataEntryWithoutReturnTypeOrSourcesIsAPlainTaskEntry()
    {
        var entry = Builder().CreateData("M", "C.M", 1, 2, 3, 4, 5, 6, null, null);

        await Check(entry, typeof(Task));
        await Assert.That(entry.HasDataSource).IsFalse();
        await Assert.That(entry.TestDataSources).IsEmpty();
    }

    [Test]
    public async Task DataEntryKeepsClassDataSources()
    {
        var entry = Builder(static () => [new ArgumentsAttribute(1)]).CreateData("M", "C.M", 1, 2, 3, 4, 5, 6, null, null);

        await Check(entry, typeof(Task), classSources: entry.ClassDataSources);
        await Assert.That(entry.ClassDataSources.Length).IsEqualTo(1);
    }

    [Test]
    public async Task DataEntriesAttachEachParameterArrayToTheirOwnMethod()
    {
        var builder = new TestEntryBuilder<SignatureTarget>(Metadata, static (_, _) => new SignatureTarget(),
            static (_, _, _, _) => default, static _ => []);

        var first = builder.CreateData(nameof(SignatureTarget.First), "C.First", 1, 0, 0, 0, 0, 0, null, Signature());
        var second = builder.CreateData(nameof(SignatureTarget.Second), "C.Second", 1, 1, 0, 0, 0, 0, null, Signature());

        var firstParameters = first.MethodMetadata.Parameters;
        var secondParameters = second.MethodMetadata.Parameters;
        await Assert.That(firstParameters).IsNotSameReferenceAs(secondParameters);
        await Assert.That(firstParameters[0]).IsNotSameReferenceAs(secondParameters[0]);
        await Assert.That(firstParameters[0].ReflectionInfo.Member.Name).IsEqualTo(nameof(SignatureTarget.First));
        await Assert.That(firstParameters[1].ReflectionInfo.Name).IsEqualTo("text");
        await Assert.That(secondParameters[0].ReflectionInfo.Member.Name).IsEqualTo(nameof(SignatureTarget.Second));
        await Assert.That(secondParameters[1].ReflectionInfo.Name).IsEqualTo("text");

        static ParameterMetadata[] Signature() =>
        [
            ParameterMetadataFactory.Create(typeof(int), "value", new ConcreteType(typeof(int)), false),
            ParameterMetadataFactory.Create(typeof(string), "text", new ConcreteType(typeof(string)), false),
        ];
    }

    private sealed class SignatureTarget
    {
        public void First(int value, string text)
        {
        }

        public void Second(int value, string text)
        {
        }
    }

    private static async Task Check(TestEntry<object> actual, Type returnType, string filePath = "main.cs",
        IDataSourceAttribute[]? classSources = null, IDataSourceAttribute[]? methodSources = null, int repeatCount = 0)
    {
        var expected = TestEntryFactory.CreateWithClassMetadata("M", "C.M", filePath, 1, Metadata,
            actual.CreateInstance, actual.InvokeBody, 2, actual.CreateAttributes, 3, returnType,
            startColumnNumber: 4, endLineNumber: 5, endColumnNumber: 6,
            hasDataSource: classSources != null || methodSources != null, repeatCount: repeatCount,
            testDataSources: methodSources, classDataSources: classSources);
        await Assert.That(actual.MethodMetadata.ReturnType).IsEqualTo(expected.MethodMetadata.ReturnType);
        await Assert.That(actual.MethodMetadata.ReturnTypeInfo).IsEqualTo(expected.MethodMetadata.ReturnTypeInfo);
        await Assert.That(actual.MethodMetadata.Name).IsEqualTo(expected.MethodMetadata.Name);
        await Assert.That(actual.MethodMetadata.Class).IsSameReferenceAs(Metadata);
        await Assert.That(actual.MethodMetadata.Type).IsEqualTo(expected.MethodMetadata.Type);
        await Assert.That(actual.MethodMetadata.TypeInfo).IsEqualTo(expected.MethodMetadata.TypeInfo);
        await Assert.That(actual.MethodMetadata.GenericTypeCount).IsEqualTo(expected.MethodMetadata.GenericTypeCount);
        await Assert.That(actual.MethodMetadata.Parameters).IsEmpty();
        await Assert.That(actual.MethodName).IsEqualTo(expected.MethodName);
        await Assert.That(actual.FullyQualifiedName).IsEqualTo(expected.FullyQualifiedName);
        await Assert.That(actual.LineNumber).IsEqualTo(expected.LineNumber);
        await Assert.That(actual.FilePath).IsEqualTo(expected.FilePath);
        await Assert.That(actual.HasDataSource).IsEqualTo(expected.HasDataSource);
        await Assert.That(actual.RepeatCount).IsEqualTo(expected.RepeatCount);
        await Assert.That(actual.MethodIndex).IsEqualTo(expected.MethodIndex);
        await Assert.That(actual.AttributeGroupIndex).IsEqualTo(expected.AttributeGroupIndex);
        await Assert.That(actual.StartColumnNumber).IsEqualTo(expected.StartColumnNumber);
        await Assert.That(actual.EndLineNumber).IsEqualTo(expected.EndLineNumber);
        await Assert.That(actual.EndColumnNumber).IsEqualTo(expected.EndColumnNumber);
    }
}

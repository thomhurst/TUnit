using System.Reflection;
using BenchmarkDotNet.Attributes;
using TUnit.Core;

namespace TUnit.Performance.Tests;

/// <summary>
/// Compares reflection scans with enumeration and filtering of metadata prepared in setup.
/// Ratios exclude metadata creation and do not measure end-to-end discovery speedups.
/// </summary>
[MemoryDiagnoser]
[JsonExporterAttribute.Full]
public class TestDiscoveryBenchmarks
{
    private const int ClassCount = 1000;
    private readonly List<TestMetadata> _testMetadata = new(ClassCount * 3);

    [GlobalSetup]
    public void Setup()
    {
        var testClass = new ClassMetadata
        {
            Type = typeof(BenchmarkTestClass),
            TypeInfo = new ConcreteType(typeof(BenchmarkTestClass)),
            Name = nameof(BenchmarkTestClass),
            Namespace = typeof(BenchmarkTestClass).Namespace,
            Assembly = new AssemblyMetadata { Name = typeof(BenchmarkTestClass).Assembly.GetName().Name! },
            Parameters = [],
            Properties = [],
            Parent = null
        };

        _testMetadata.Clear();
        for (int i = 0; i < ClassCount; i++)
        {
            _testMetadata.Add(CreateMetadata($"TestMethod_{i}", 10, typeof(void),
                [new CategoryAttribute("Unit"), new CategoryAttribute("Performance")]));
            _testMetadata.Add(CreateMetadata($"ParameterizedTest_{i}", 20, typeof(void),
                [new CategoryAttribute("Integration")],
                [IntParameter("a"), IntParameter("b"), IntParameter("c")]));
            _testMetadata.Add(CreateMetadata($"AsyncTest_{i}", 30, typeof(Task),
                [new CategoryAttribute("Async")]));
        }

        static ParameterMetadata IntParameter(string name) =>
            new ParameterMetadata<int> { Name = name, TypeInfo = new ConcreteType(typeof(int)) };

        TestMetadata CreateMetadata(string name, int line, Type returnType, Attribute[] attributes,
            ParameterMetadata[]? parameters = null) =>
            TestMetadataFactory.Create<BenchmarkTestClass>(
                testName: name,
                testMethodName: name,
                lineNumber: line,
                invokeTypedTest: static (_, _, _) => ValueTask.CompletedTask,
                attributeFactory: () => attributes,
                instanceFactory: static (_, _) => new BenchmarkTestClass(),
                methodMetadata: MethodMetadataFactory.Create(name, typeof(BenchmarkTestClass), returnType,
                    testClass, parameters: parameters),
                testSessionId: "benchmark",
                filePath: "/test/file.cs");
    }

    [Benchmark(Baseline = true)]
    public int DiscoverTests_ReflectionMode()
    {
        var count = 0;
        for (int i = 0; i < ClassCount; i++)
        {
            var type = typeof(BenchmarkTestClass);
            _ = type.GetProperties();
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (method.IsDefined(typeof(TestAttribute), inherit: false))
                {
                    _ = method.GetParameters();
                    _ = method.GetCustomAttributes<CategoryAttribute>(inherit: false);
                    count++;
                }
            }
        }

        return count;
    }

    [Benchmark]
    public int DiscoverTests_DelegateMode()
    {
        // Enumerate every entry as the reflection baseline does. List.Count would skip discovery.
        var count = 0;
        foreach (var _ in _testMetadata)
        {
            count++;
        }

        return count;
    }

    [Benchmark]
    public int DiscoverTests_WithFiltering() =>
        _testMetadata.Count(t => t.TestName.Contains("Test_5"));

    [Benchmark]
    public int DiscoverTests_WithCategories() =>
        _testMetadata.Count(t => Array.Exists(t.AttributeFactory(),
            static attribute => attribute is CategoryAttribute { Category: "Performance" }));

    private class BenchmarkTestClass
    {
        public string Name { get; set; } = string.Empty;

        [Test, Category("Unit"), Category("Performance")]
        public void TestMethod() { }

        [Test, TUnit.Core.Arguments(1, 2, 3), Category("Integration")]
        public void ParameterizedTest(int a, int b, int c) { }

        [Test, Category("Async")]
        public Task AsyncTest() => Task.CompletedTask;
    }
}

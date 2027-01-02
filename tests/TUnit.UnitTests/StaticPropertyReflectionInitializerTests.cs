using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Core;

namespace TUnit.UnitTests;

public class StaticPropertyReflectionInitializerTests
{
    [Test]
    public async Task InitializeAllStaticPropertiesAsync_ScansUserAssembliesNamedMicrosoftOrSystem()
    {
        var microsoftAssembly = CompileAndLoad(
            "Microsoft.MyFixtures.Issue8271",
            """
            using TUnit.Core;

            namespace Microsoft.MyFixtures.Issue8271;

            public class MyFixture
            {
                public string Value => "initialized";
            }

            public class FixtureHolder
            {
                [ClassDataSource<MyFixture>]
                public static MyFixture? Instance { get; set; }
            }
            """);

        var systemAssembly = CompileAndLoad(
            "SystemTests.Shared.Issue8271",
            """
            using TUnit.Core;

            namespace SystemTests.Shared.Issue8271;

            public class SharedFixture
            {
                public string Value => "shared";
            }

            public class SharedHolder
            {
                [ClassDataSource<SharedFixture>]
                public static SharedFixture? Instance { get; set; }
            }
            """);

        await StaticPropertyReflectionInitializer.InitializeAllStaticPropertiesAsync();

        var microsoftHolder = microsoftAssembly.GetType("Microsoft.MyFixtures.Issue8271.FixtureHolder")!;
        var microsoftInstance = microsoftHolder.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)!.GetValue(null);
        await Assert.That(microsoftInstance).IsNotNull();

        var systemHolder = systemAssembly.GetType("SystemTests.Shared.Issue8271.SharedHolder")!;
        var systemInstance = systemHolder.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)!.GetValue(null);
        await Assert.That(systemInstance).IsNotNull();

        await Assert.That(StaticPropertyReflectionInitializer.ShouldScanAssembly(microsoftAssembly)).IsTrue();
        await Assert.That(StaticPropertyReflectionInitializer.ShouldScanAssembly(systemAssembly)).IsTrue();
    }

    [Test]
    public async Task IsFrameworkAssembly_DistinguishesMicrosoftSignedFrameworkFromUserLibraries()
    {
        // Real Microsoft-signed framework assemblies are skipped
        await Assert.That(StaticPropertyReflectionInitializer.IsFrameworkAssembly(typeof(object).Assembly.GetName())).IsTrue();
        await Assert.That(StaticPropertyReflectionInitializer.IsFrameworkAssembly(typeof(Uri).Assembly.GetName())).IsTrue();
        await Assert.That(StaticPropertyReflectionInitializer.IsFrameworkAssembly(typeof(CSharpCompilation).Assembly.GetName())).IsTrue();
        await Assert.That(StaticPropertyReflectionInitializer.IsFrameworkAssembly(typeof(Microsoft.Extensions.Logging.ILogger).Assembly.GetName())).IsTrue();
        await Assert.That(StaticPropertyReflectionInitializer.IsFrameworkAssembly(new AssemblyName("mscorlib"))).IsTrue();
        await Assert.That(StaticPropertyReflectionInitializer.IsFrameworkAssembly(new AssemblyName("netstandard"))).IsTrue();
        await Assert.That(StaticPropertyReflectionInitializer.IsFrameworkAssembly(new AssemblyName("testhost"))).IsTrue();

        // Unsigned or non-Microsoft-signed user libraries named System* or Microsoft* are NOT skipped
        await Assert.That(StaticPropertyReflectionInitializer.IsFrameworkAssembly(new AssemblyName("Microsoft.MyFixtures"))).IsFalse();
        await Assert.That(StaticPropertyReflectionInitializer.IsFrameworkAssembly(new AssemblyName("System.MyFixtures"))).IsFalse();
        await Assert.That(StaticPropertyReflectionInitializer.IsFrameworkAssembly(new AssemblyName("SystemTests.Shared"))).IsFalse();
        await Assert.That(StaticPropertyReflectionInitializer.IsFrameworkAssembly(new AssemblyName("MicrosoftGraphFixtures"))).IsFalse();

        var customSigned = new AssemblyName("Microsoft.MySignedFixtures");
        customSigned.SetPublicKeyToken([0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);
        await Assert.That(StaticPropertyReflectionInitializer.IsFrameworkAssembly(customSigned)).IsFalse();

        // Framework and TUnit assemblies are excluded by ShouldScanAssembly
        await Assert.That(StaticPropertyReflectionInitializer.ShouldScanAssembly(typeof(object).Assembly)).IsFalse();
        await Assert.That(StaticPropertyReflectionInitializer.ShouldScanAssembly(typeof(TestAttribute).Assembly)).IsFalse();
    }

    private static System.Reflection.Assembly CompileAndLoad(string assemblyName, string source)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(TestAttribute).Assembly.Location),
        };

        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var systemRuntime = Path.Combine(runtimeDir, "System.Runtime.dll");
        if (File.Exists(systemRuntime))
        {
            references.Add(MetadataReference.CreateFromFile(systemRuntime));
        }

        var compilation = CSharpCompilation.Create(
            assemblyName,
            [syntaxTree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        if (!emitResult.Success)
        {
            var diagnostics = string.Join(Environment.NewLine, emitResult.Diagnostics);
            throw new InvalidOperationException($"Failed to compile test assembly {assemblyName}:{Environment.NewLine}{diagnostics}");
        }

        return System.Reflection.Assembly.Load(peStream.ToArray());
    }
}

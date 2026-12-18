using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace TUnit.Mocks.SourceGenerator.Tests;

/// <summary>
/// Regression tests for #8166: a mocked type whose type parameter carries the
/// <c>allows ref struct</c> anti-constraint (for example <c>IComparer&lt;T&gt;</c> on .NET 10) copied
/// it onto generated setup members, which pass the type parameter to <c>Arg&lt;T&gt;</c> (CS9244).
/// </summary>
public class Issue8166Tests : SnapshotTestBase
{
#if NET9_0_OR_GREATER
    [Test]
    public void Comparer_Mock_Compiles()
    {
        AssertMockCodeCompiles("""
            using System.Collections.Generic;
            using TUnit.Mocks;
            using TUnit.Mocks.Arguments;
            using TUnit.Mocks.Generated;

            public class Usage
            {
                public int Create()
                {
                    var mock = Mock.Of<IComparer<int>>();
                    mock.Compare(1, Arg.Any<int>()).Returns(-1);
                    return mock.Object.Compare(1, 2);
                }
            }
            """);
    }

    [Test]
    public void AntiConstrained_Interface_From_Metadata_Compiles()
    {
        var reference = CreateExternalAssemblyReference("""
            namespace External;
            public interface IService<T> where T : allows ref struct
            {
                int Compare(T x, T y);
                T Create();
                void Accept(T value);
                int this[T key] { get; set; }
            }
            """);

        AssertMockCodeCompiles("""
            using TUnit.Mocks;
            using TUnit.Mocks.Arguments;
            using TUnit.Mocks.Generated;

            public class Usage
            {
                public int Create()
                {
                    var mock = Mock.Of<External.IService<int>>();
                    mock.Compare(1, Arg.Any<int>()).Returns(-1);
                    mock.Create().Returns(4);
                    mock.Item(3).Returns(30);
                    mock.Accept(7).WasCalled(Times.Never);
                    return mock.Object.Compare(1, 2) + mock.Object.Create() + mock.Object[3];
                }
            }
            """, [reference]);
    }

    [Test]
    public void Anti_Constraint_Is_Kept_Only_When_No_Member_Signature_Uses_The_Type_Parameter()
    {
        var sources = RunGenerator("""
            using TUnit.Mocks;

            public delegate void Handler<T>(T value) where T : allows ref struct;

            public interface IEventsOnly<T> where T : allows ref struct
            {
                event Handler<T>? Changed;
                string Name { get; }
            }

            public interface IUsesIt<T> where T : allows ref struct
            {
                event Handler<T>? Changed;
                T Current { get; }
            }

            public class Usage
            {
                public void Create()
                {
                    Mock.Of<IEventsOnly<int>>();
                    Mock.Of<IUsesIt<int>>();
                }
            }
            """);

        var eventsOnly = string.Join(Environment.NewLine, sources.Where(s => s.Contains("class IEventsOnly_T_MockImpl<T>")));
        var usesIt = string.Join(Environment.NewLine, sources.Where(s => s.Contains("class IUsesIt_T_MockImpl<T>")));

        if (!eventsOnly.Contains("where T : allows ref struct"))
        {
            throw new InvalidOperationException($"An event-only type parameter must keep 'allows ref struct':{Environment.NewLine}{eventsOnly}");
        }

        if (usesIt.Length == 0 || usesIt.Contains("allows ref struct"))
        {
            throw new InvalidOperationException($"A type parameter used by a property must drop 'allows ref struct':{Environment.NewLine}{usesIt}");
        }
    }

    [Test]
    public void Generic_Method_With_AntiConstrained_Type_Parameter_From_Metadata_Compiles()
    {
        // #8169: a method type parameter cannot drop the inherited anti-constraint, so its values
        // are handled like ref structs: never boxed or matched. Without NET9_0_OR_GREATER the setup
        // leaves them out; Issue8169Tests in TUnit.Mocks.Tests covers the RefStructArg<T> overloads.
        var reference = CreateExternalAssemblyReference("""
            namespace External;
            public interface IMeasurer
            {
                int Measure<U>(U value) where U : allows ref struct;
                void Accept<U>(string name, U value) where U : allows ref struct;
                U Create<U>() where U : allows ref struct;
            }
            public abstract class MeasurerBase
            {
                public abstract int Measure<U>(U value) where U : allows ref struct;
            }
            """);

        AssertMockCodeCompiles("""
            using TUnit.Mocks;
            using TUnit.Mocks.Generated;

            public ref struct Payload { public int Value; }

            public class Usage
            {
                public int Create()
                {
                    var mock = Mock.Of<External.IMeasurer>();
                    mock.Measure<int>().Returns(5);
                    mock.Accept<Payload>("name").WasCalled(Times.Never);
                    var partial = Mock.Of<External.MeasurerBase>();
                    partial.Measure<Payload>().Returns(3);
                    return mock.Object.Measure(new Payload()) + mock.Object.Create<int>() + partial.Object.Measure(1);
                }
            }
            """, [reference]);
    }

    private static void AssertMockCodeCompiles(string source, MetadataReference[]? additionalReferences = null)
    {
        // The pinned test Roslyn predates C# 14 extension blocks. Every other generated file must
        // compile and emit here; Issue8166Tests in TUnit.Mocks.Tests compiles and runs the
        // complete output with the SDK.
        // NET9_0_OR_GREATER stays undefined: it turns on more extension blocks, which this Roslyn
        // cannot parse. The runtime tests cover the generated NET9_0_OR_GREATER branches.
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var errors = GetGeneratedCompilationErrors(source, additionalReferences, parseOptions)
            .Where(error => error.Location.SourceTree?.FilePath is not { } path
                || !(path.EndsWith("_MockStaticExtension.g.cs", StringComparison.Ordinal)
                    || path.EndsWith("_MockMembers.g.cs", StringComparison.Ordinal) && error.Id == "CS1520"))
            .ToList();

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Generated compilation failed:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        }
    }
#endif
}

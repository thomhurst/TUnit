using Verifier = TUnit.Analyzers.Tests.Verifiers.CSharpAnalyzerVerifier<TUnit.Analyzers.TestDataAnalyzer>;

namespace TUnit.Analyzers.Tests;

/// <summary>
/// TUnit0001 accepts the row shapes both execution modes bind, using the generic unification they share, and still
/// reports rows that bind no parameter list.
/// </summary>
public class SharedRowBindingTests : BaseAnalyzerTests
{
    // #7587: an omitted plain trailing array receives an empty array.
    [Test]
    public async Task Scalar_Row_Omits_A_Plain_Trailing_Array()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using System.Collections.Generic;
            using TUnit.Core;
            public class Tests<T>
            {
                public static IEnumerable<int> Rows() => [1];
                [Test, MethodDataSource(nameof(Rows))]
                public void Run(T first, T[] rest) { }
            }
            """);
    }

    [Test]
    public async Task Tuple_Row_Omits_A_Plain_Trailing_Array()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using System.Collections.Generic;
            using TUnit.Core;
            public class Tests<T>
            {
                public static IEnumerable<(int, string)> Rows() => [(1, "a")];
                [Test, MethodDataSource(nameof(Rows))]
                public void Run(T first, string label, T[] rest) { }
            }
            """);
    }

    // #7587: extra tuple columns are collected by a trailing params array.
    [Test]
    public async Task Tuple_Row_Extra_Columns_Fill_A_Params_Array()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using System.Collections.Generic;
            using TUnit.Core;
            public class Tests<T>
            {
                public static IEnumerable<(int, int, int)> Rows() => [(1, 2, 3)];
                [Test, MethodDataSource(nameof(Rows))]
                public void Run(T first, params T[] rest) { }
            }
            """);
    }

    [Test]
    public async Task Collected_Columns_Must_Still_Fit()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using System.Collections.Generic;
            using TUnit.Core;
            public class Tests
            {
                public static IEnumerable<(int, string, string)> Rows() => [(1, "a", "b")];
                [Test, {|#0:MethodDataSource(nameof(Rows))|}]
                public void Run(int first, params int[] rest) { }
            }
            """,
            Verifier.Diagnostic(Rules.WrongArgumentTypeTestData).WithLocation(0).WithArguments("int, string, string", "int, int[]"));
    }

    [Test]
    public async Task Omitting_A_Required_Parameter_Is_Still_Reported()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using System.Collections.Generic;
            using TUnit.Core;
            public class Tests
            {
                public static IEnumerable<(int, string)> Rows() => [(1, "a")];
                [Test, {|#0:MethodDataSource(nameof(Rows))|}]
                public void Run(int first, string label, int required) { }
            }
            """,
            Verifier.Diagnostic(Rules.WrongArgumentTypeTestData).WithLocation(0).WithArguments("int, string", "int, string, int"));
    }

    // #7622: an explicit [GenerateGenericTest] type closes T over the whole reference tuple.
    [Test]
    public async Task Explicit_Generic_Type_Takes_The_Whole_Reference_Tuple()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using System;
            using System.Collections.Generic;
            using TUnit.Core;
            public class Tests
            {
                public static IEnumerable<Tuple<int, string>> Rows() => [Tuple.Create(1, "tuple")];

                [Test]
                [GenerateGenericTest(typeof(Tuple<int, string>))]
                [MethodDataSource(nameof(Rows))]
                public void WholeRow<T>(T row) { }
            }
            """);
    }

    // #7489: T[] inside a tuple parameter infers T from the element's array type.
    [Test]
    public async Task Generic_Array_Element_Inside_A_Tuple_Parameter()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using System.Threading;
            using System.Threading.Tasks;
            using TUnit.Core;
            using TUnit.Core.Interfaces;

            public class TupleArrayTests
            {
                public static (Fixture, CancellationToken, int[]) Row()
                    => (new Fixture(), default, new[] { 1, 2 });

                [Test, MethodDataSource(nameof(Row))]
                public void Test<T>((Fixture, CancellationToken, T[]) row) { }

                public struct Fixture : IAsyncInitializer
                {
                    public Task InitializeAsync() => Task.CompletedTask;
                }
            }
            """);
    }

    // #7520: a type parameter inferred only inside a tuple or array element must satisfy its constraints.
    [Test]
    public async Task Nested_Inferred_Type_Breaking_A_Constraint_Is_Reported()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using TUnit.Core;
            public class C
            {
                public static (int, string[]) Row() => default;
                [Test, {|#0:MethodDataSource(nameof(Row))|}]
                public void Test<T>((int, T[]) row) where T : struct { }
            }
            """,
            Verifier.Diagnostic(Rules.WrongArgumentTypeTestData).WithLocation(0).WithArguments("(int, string[])", "(int, T[])"));
    }

    [Test]
    public async Task Nested_Inferred_Type_Meeting_A_Constraint_Is_Accepted()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using TUnit.Core;
            public class C
            {
                public static (int, int[]) Row() => default;
                [Test, MethodDataSource(nameof(Row))]
                public void Test<T>((int, T[]) row) where T : struct { }
            }
            """);
    }

    [Test]
    public async Task Nested_Constraint_Is_Not_Checked_Beside_Explicit_Generic_Types()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using TUnit.Core;
            public class C
            {
                public static (int, object[]) Row() => default;
                [Test, GenerateGenericTest(typeof(int)), MethodDataSource(nameof(Row))]
                public void Test<T>((int, T[]) row) where T : struct { }
            }
            """);
    }

    // A member declared as object may hold an enumerable that both modes read as one row per element (#7178).
    [Test]
    public async Task Object_Declared_Method_Source_Is_Checked_At_Run_Time()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using TUnit.Core;
            public class C
            {
                public static object MethodRows() => new[] { 55, 56 };
                [Test, MethodDataSource(nameof(MethodRows))]
                public void Method(int value) { }
            }
            """);
    }

    [Test]
    public async Task Sealed_Declared_Method_Source_Is_Still_Checked()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using TUnit.Core;
            public sealed class Box { }
            public class C
            {
                public static Box MethodRows() => new();
                [Test, {|#0:MethodDataSource(nameof(MethodRows))|}]
                public void Method(int value) { }
            }
            """,
            Verifier.Diagnostic(Rules.WrongArgumentTypeTestData).WithLocation(0).WithArguments("Box", "int"));
    }
}

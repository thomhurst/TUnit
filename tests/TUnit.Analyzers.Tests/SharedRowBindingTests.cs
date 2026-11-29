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

    // #7883 review: a row the whole reading binds is not reported by the nested-constraint check.
    [Test]
    public async Task Nested_Constraint_Check_Respects_A_Whole_Row_Reading()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using System.Collections.Generic;
            using TUnit.Core;
            public class C
            {
                public static IEnumerable<((string, int), int)> Rows() => [(("a", 1), 2)];
                [Test, MethodDataSource(nameof(Rows))]
                public void Run<T>((T, int) row, int extra = 0) where T : struct { }
            }
            """);
    }

    // #7883 review: an inner Func inside TestDataRow is removed before the row's shape is read.
    [Test]
    public async Task Inner_Func_Inside_TestDataRow_Is_Unwrapped()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using System;
            using System.Collections.Generic;
            using TUnit.Core;
            public class C
            {
                public static IEnumerable<TestDataRow<Func<(int, int, int)>>> Rows() => [new(() => (1, 2, 3))];
                [Test, MethodDataSource(nameof(Rows))]
                public void Run(params int[] values) { }
            }
            """);
    }

    // #7883 review: a property a derived class hides is not checked against the derived class's members.
    [Test]
    public async Task Hidden_Base_Property_Is_Not_Checked()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using System.Collections.Generic;
            using TUnit.Core;
            public abstract class Base
            {
                [MethodDataSource(nameof(Rows))]
                public int Value { get; init; }
                public static int Rows() => 1;
            }
            public class Derived : Base
            {
                [MethodDataSource(nameof(Rows))]
                public new string Value { get; init; } = "";
                public static new string Rows() => "a";
                [Test]
                public void Test() { }
            }
            """,
            // Only the advice to mark the properties required; no TUnit0001 for the hidden base property.
            Verifier.Diagnostic(Rules.PropertyRequiredNotSet).WithSpan(6, 16, 6, 21),
            Verifier.Diagnostic(Rules.PropertyRequiredNotSet).WithSpan(12, 23, 12, 28));
    }

    // #7883 review: an inner Func is invoked only inside a TestDataRow, so a bare Func<Func<int>> row is reported.
    [Test]
    public async Task Inner_Func_Without_TestDataRow_Is_Not_Unwrapped()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using System;
            using System.Collections.Generic;
            using TUnit.Core;
            public class C
            {
                public static IEnumerable<Func<Func<int>>> Rows() => [() => () => 1];
                [Test, {|#0:MethodDataSource(nameof(Rows))|}]
                public void Run(int value, int extra = 0) { }
            }
            """,
            Verifier.Diagnostic(Rules.WrongArgumentTypeTestData).WithLocation(0).WithArguments("Func<int>", "int"));
    }

    // #7883 review: a private property does not hide a public base property.
    [Test]
    public async Task Private_Property_Does_Not_Hide_A_Public_Base_Property()
    {
        await Verifier.VerifyAnalyzerAsync(
            """
            using TUnit.Core;
            public abstract class Base
            {
                [{|#0:MethodDataSource("Rows")|}]
                public int Value { get; init; }
            }
            public class Derived : Base
            {
                private new string Value { get; init; } = "";
                public static string Rows() => "a";
                [Test]
                public void Test() { }
            }
            """,
            Verifier.Diagnostic(Rules.WrongArgumentTypeTestData).WithLocation(0).WithArguments("string", "int"),
            Verifier.Diagnostic(Rules.PropertyRequiredNotSet).WithSpan(5, 16, 5, 21));
    }
}

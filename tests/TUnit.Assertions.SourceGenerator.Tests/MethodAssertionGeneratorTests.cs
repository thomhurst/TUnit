using TUnit.Assertions.SourceGenerator.Generators;
using TUnit.Assertions.SourceGenerator.Tests.Options;

namespace TUnit.Assertions.SourceGenerator.Tests;

internal class MethodAssertionGeneratorTests : TestsBase<MethodAssertionGenerator>
{
    [Test]
    public Task BoolMethod() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "BoolMethodAssertion.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.FirstOrDefault(f => f.Contains("IsPositive_Assertion"));
            await Assert.That(mainFile).IsNotNull();
            await Assert.That(mainFile!).Contains("Int_IsPositive_Assertion");
            await Assert.That(mainFile!).Contains("Int_IsGreaterThan_Int_Assertion");
            await Assert.That(mainFile!).Contains("public static Int_IsPositive_Assertion IsPositive");
        });

    [Test]
    public Task AssertionResultMethod() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "AssertionResultMethodAssertion.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.FirstOrDefault(f => f.Contains("IsEven_Assertion"));
            await Assert.That(mainFile).IsNotNull();
            await Assert.That(mainFile!).Contains("Int_IsEven_Assertion");
            await Assert.That(mainFile!).Contains("Int_IsBetween_Int_Int_Assertion");
            await Assert.That(mainFile!).Contains("return Task.FromResult(value!.IsEven())"); // AssertionResult wrapped in Task
        });

    [Test]
    public Task AsyncBoolMethod() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "AsyncBoolAssertion.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.FirstOrDefault(f => f.Contains("IsPositiveAsync_Assertion"));
            await Assert.That(mainFile).IsNotNull();
            await Assert.That(mainFile!).Contains("IsPositiveAsync_Assertion");
            await Assert.That(mainFile!).Contains("var result = await"); // Awaits Task<bool>
            // The Task<bool> branch's failure-return must terminate with a single `);` —
            // a `));` (two closing parens) is a literal C# syntax error that pins this
            // assertion against the regression where the emit had an extra closing paren.
            await Assert.That(mainFile!).DoesNotContain("Failed($\"found {value}\"));");
            await Assert.That(mainFile!).Contains("Failed($\"found {value}\");");
        });

    [Test]
    public Task AsyncAssertionResultMethod() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "AsyncAssertionResultAssertion.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.FirstOrDefault(f => f.Contains("IsEvenAsync_Assertion"));
            await Assert.That(mainFile).IsNotNull();
            await Assert.That(mainFile!).Contains("IsEvenAsync_Assertion");
            await Assert.That(mainFile!).Contains("return await"); // Awaits and returns
        });

    [Test]
    public Task GenericMethodWithNonInferableTypeParameter() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "GenericMethodWithNonInferableTypeParameter.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.FirstOrDefault(f => f.Contains("IsErrorOfType"));
            await Assert.That(mainFile).IsNotNull();
            // Verify the method call includes type arguments
            await Assert.That(mainFile!).Contains("value!.IsErrorOfType<TValue, TError>()");
            // Verify the assertion class is generic
            await Assert.That(mainFile!).Contains("ResultTValue_IsErrorOfType_Assertion<TValue, TError>");
            // Verify the constraint is preserved
            await Assert.That(mainFile!).Contains("where TError : System.Exception");
        });

    [Test]
    public Task MethodWithComparableConstraint() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "MethodWithComparableConstraint.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            await Assert.That(mainFile).IsNotNull();

            // Verify IsGreaterThan generates with constraint
            await Assert.That(mainFile).Contains("Int_IsGreaterThan_T_Assertion<T>");
            await Assert.That(mainFile).Contains("where T : System.IComparable<T>");
            await Assert.That(mainFile).Contains("IsGreaterThan<T>(this IAssertionSource<int> source");

            // Verify IsBetween generates with constraint
            await Assert.That(mainFile).Contains("Int_IsBetween_T_T_Assertion<T>");
            await Assert.That(mainFile).Contains("IsBetween<T>(this IAssertionSource<int> source");
        });

    [Test]
    public Task MethodWithMultipleConstraints() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "MethodWithMultipleConstraints.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            await Assert.That(mainFile).IsNotNull();

            // Verify all constraints are preserved
            await Assert.That(mainFile).Contains("String_HasProperty_T_Assertion<T>");
            await Assert.That(mainFile).Contains("where T : class, System.IComparable<T>, new()");
            await Assert.That(mainFile).Contains("HasProperty<T>(this IAssertionSource<string> source");
        });

    [Test]
    public Task MethodWithReferenceTypeConstraint() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "MethodWithReferenceTypeConstraint.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            await Assert.That(mainFile).IsNotNull();

            // Verify class constraint is preserved
            await Assert.That(mainFile).Contains("String_IsNullOrDefault_T_Assertion<T>");
            await Assert.That(mainFile).Contains("where T : class");
            await Assert.That(mainFile).Contains("IsNullOrDefault<T>(this IAssertionSource<string> source");
        });

    [Test]
    public Task MethodWithValueTypeConstraint() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "MethodWithValueTypeConstraint.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            await Assert.That(mainFile).IsNotNull();

            // Verify struct constraint is preserved
            await Assert.That(mainFile).Contains("Int_IsDefault_T_Assertion<T>");
            await Assert.That(mainFile).Contains("where T : struct");
            await Assert.That(mainFile).Contains("IsDefault<T>(this IAssertionSource<int> source");
        });

    [Test]
    public Task MethodWithUnmanagedConstraint() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "MethodWithUnmanagedConstraint.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            await Assert.That(mainFile).IsNotNull();

            // 'unmanaged' preserved as-is: not combined with 'struct' (CS0449) and
            // not silently downgraded to 'struct' (#6471)
            await Assert.That(mainFile).Contains("Int_IsBlittableDefault_T_Assertion<T>");
            await Assert.That(mainFile).Contains("where T : unmanaged");
            await Assert.That(mainFile).DoesNotContain("struct, unmanaged");
            await Assert.That(mainFile).DoesNotContain("where T : struct");
        });

    [Test]
    public Task MethodWithNotNullConstraint() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "MethodWithNotNullConstraint.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            await Assert.That(mainFile).IsNotNull();

            // Verify notnull constraint is preserved
            await Assert.That(mainFile).Contains("String_HasValue_T_Assertion<T>");
            await Assert.That(mainFile).Contains("where T : notnull");
            await Assert.That(mainFile).Contains("HasValue<T>(this IAssertionSource<string> source");
        });

    [Test]
    public Task FileScopedClassWithInlining() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "FileScopedClassAssertion.cs"),
        async generatedFiles =>
        {
            // Snapshot test - the actual verification is done by snapshot comparison
            await Assert.That(generatedFiles.Count).IsGreaterThanOrEqualTo(1);
        });

    [Test]
    public Task MethodWithDefaultValues() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "MethodWithDefaultValues.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            await Assert.That(mainFile).IsNotNull();

            // Verify that the default value is preserved in the extension method
            await Assert.That(mainFile).Contains("bool exact = true");
        });

    [Test]
    public Task ValueTypeDefaultParameter() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "ValueTypeDefaultParameterAssertion.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            await Assert.That(mainFile).IsNotNull();

            // A non-nullable value-type parameter declared with `= default` must render as
            // the bare `default` literal, not `= null`. The literal `null` is invalid for a
            // non-nullable value type and produces CS1750. The trailing comma anchors the
            // assertion to bare `default`, ruling out the longer `default(TypeName)` form.
            await Assert.That(mainFile).Contains("CancellationToken token = default,");
            await Assert.That(mainFile).DoesNotContain("CancellationToken token = null");

            await CompileChecker.AssertNoErrors(generatedFiles);
        });

#if NET
    // RequiresUnreferencedCode/RequiresDynamicCode don't exist on .NET Framework
    [Test]
    public Task EscapedLiterals() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "EscapedLiteralsAssertion.cs"),
        new RunTestOptions { PreprocessorSymbols = ["NET"] },
        async generatedFiles =>
        {
            var mainFile = string.Join("\n", generatedFiles);

            // Values from the compilation are already unescaped, so they must be re-escaped
            // when written back out as C# literals.
            await Assert.That(mainFile).Contains("""return "to be \"quoted\" \\t here";""");
            await Assert.That(mainFile).Contains("""[System.Obsolete("Use \"IsQuotedV2\" \\ instead", DiagnosticId = "ID\\1", UrlFormat = "https://example.com/\"{0}\"")]""");
            await Assert.That(mainFile).Contains("""[System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Needs \"reflection\" \\ here", Url = "https://example.com/\"ruc\"")]""");
            await Assert.That(mainFile).Contains("""[System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Needs \"dynamic\" \\ code", Url = "https://example.com/\\dyn")]""");

            // Interpolation holes still evaluate; only the literal text is escaped.
            await Assert.That(mainFile).Contains("""return $"to contain \"{_needle}\" \\ {_needle.Length} chars";""");

            // Braces and quotes inside a hole's expression belong to the expression, not the text.
            await Assert.That(mainFile).Contains("""return $"to match \"{_needle.Replace("{", "(")}\" {{literal}}";""");

            // Verbatim, interpolated, verbatim-interpolated and raw literals inside a hole follow their own
            // escape rules: a backslash in @"\" does not escape the closing quote.
            await Assert.That(mainFile).Contains("""return $"to match {_needle.Replace(@"\", string.Empty)} \\";""");
            await Assert.That(mainFile).Contains("""return $"to wrap {$@"<{_needle}>\"} and {@$"[{_needle.Replace("}", "")}]"}";""");
            await Assert.That(mainFile).Contains("""""return $"to raw {_needle + """say "hi" \"""} and {$"""<{_needle}>"""}";""""");

            // A format clause is literal text, so its quotes and backslashes are escaped; an alignment is not.
            await Assert.That(mainFile).Contains("""return $"to have {_needle.Length:0'\"x\\'} chars, {_needle,5} aligned";""");

            await Assert.That(mainFile).Contains("""string needle = "a\"b\\c", char separator = '\\', char quote = '\''""");

            await CompileChecker.AssertNoErrors(generatedFiles);
        });
#endif

#if NET8_0_OR_GREATER
    [Test]
    public Task RefStructParameter() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "RefStructParameterAssertion.cs"),
        new RunTestOptions { PreprocessorSymbols = ["NET8_0_OR_GREATER"] },
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            await Assert.That(mainFile).IsNotNull();

            // Verify that the field type is string, not the ref struct
            await Assert.That(mainFile).Contains("private readonly string _message;");
            await Assert.That(mainFile).Contains("private readonly string _suffix;");

            // Verify that the extension method converts the ref struct to string
            await Assert.That(mainFile).Contains("message.ToStringAndClear()");
            await Assert.That(mainFile).Contains("suffix.ToStringAndClear()");

            // Verify the constructor takes string, not the ref struct
            await Assert.That(mainFile).Contains("string message)");
            await Assert.That(mainFile).Contains("string suffix)");

            // Verify that .ToStringAndClear() is removed in the inlined body
            // (since the field is already a string)
            // The inlined body should use _message directly, not _message.ToStringAndClear()
            await Assert.That(mainFile).Contains("value!.Contains(_message)");
        });
#endif

    [Test]
    public Task AssertionResultOfTMethod() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "AssertionResultOfTMethodAssertion.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            await Assert.That(mainFile).Contains("IEnumerableString_ContainsMatch_String_Assertion");
            // Terminal assertion: should have _result field
            await Assert.That(mainFile).Contains("private string? _result;");
            // Terminal assertion: should have new GetAwaiter
            await Assert.That(mainFile).Contains("public new System.Runtime.CompilerServices.TaskAwaiter<string> GetAwaiter()");
            // Should unwrap AssertionResult<T> to AssertionResult
            await Assert.That(mainFile).Contains("var typedResult =");
            await Assert.That(mainFile).Contains("_result = typedResult.Value;");
        });

    [Test]
    public Task AssertionResultOfValueTypeMethod() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "AssertionResultOfValueTypeAssertion.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            // A value-type result keeps its type, so the awaiter can return it (T? would be Nullable<T>)
            await Assert.That(mainFile).Contains("private int _result;");
            await Assert.That(mainFile).Contains("public new System.Runtime.CompilerServices.TaskAwaiter<int> GetAwaiter()");
            // A nullable value-type result stays Nullable<T>
            await Assert.That(mainFile).Contains("private int? _result;");
            await Assert.That(mainFile).Contains("public new System.Runtime.CompilerServices.TaskAwaiter<int?> GetAwaiter()");
            // A type parameter constrained to struct is a value type too
            await Assert.That(mainFile).Contains("private T _result;");
            await Assert.That(mainFile).Contains("public new System.Runtime.CompilerServices.TaskAwaiter<T> GetAwaiter()");
        });

    [Test]
    public Task AsyncAssertionResultOfTMethod() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "AsyncAssertionResultOfTAssertion.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            await Assert.That(mainFile).Contains("IEnumerableString_ContainsMatchAsync_String_Assertion");
            // Terminal assertion: should have _result field
            await Assert.That(mainFile).Contains("private string? _result;");
            // Terminal assertion: should have new GetAwaiter
            await Assert.That(mainFile).Contains("public new System.Runtime.CompilerServices.TaskAwaiter<string> GetAwaiter()");
            // Async: should await the method call
            await Assert.That(mainFile).Contains("var typedResult = await");
            await Assert.That(mainFile).Contains("_result = typedResult.Value;");
        });

    [Test]
    public Task ArrayTargetType() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "ArrayTargetAssertion.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.FirstOrDefault(f => f.Contains("ContainsMessage"));
            await Assert.That(mainFile).IsNotNull();
            // Verify extension method targets IAssertionSource<string[]>
            await Assert.That(mainFile!).Contains("IAssertionSource<string[]>");
            await Assert.That(mainFile!).Contains("StringArray_ContainsMessage_String_Bool_Assertion");
        });

    [Test]
    public Task ParamsParameter() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "ParamsParameterAssertion.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            await Assert.That(mainFile).IsNotNull();

            // Edge 1: canonical CS0231 shape: required parameter followed by params.
            // The [CallerArgumentExpression(nameof(label))] block must sit BEFORE the
            // params array; if the order ever regresses, this single substring fails
            // ahead of the compile-clean gate below.
            await Assert.That(mainFile).Contains(
                "ContainsAny(this IAssertionSource<string> source, string label, [CallerArgumentExpression(nameof(label))] string? labelExpression = null, params string[] candidates)");

            // Edge 2: multiple required parameters preceding params. Every diagnostic
            // parameter is emitted, in source order, ahead of the params array.
            await Assert.That(mainFile).Contains(
                "IsBetweenExcluding(this IAssertionSource<int> source, int min, int max, [CallerArgumentExpression(nameof(min))] string? minExpression = null, [CallerArgumentExpression(nameof(max))] string? maxExpression = null, params int[] excluded)");

            // Edge 3: optional defaulted parameter before params. The default value
            // is preserved and the diagnostic parameter still precedes params.
            await Assert.That(mainFile).Contains(
                "MeetsLength(this IAssertionSource<string> source, int minLength = 1, [CallerArgumentExpression(nameof(minLength))] string? minLengthExpression = null, params string[] suffixes)");

            // Edge 4: generic-typed parameters. The generic substitutions are
            // preserved and the diagnostic for the required generic param precedes
            // the generic params array.
            await Assert.That(mainFile).Contains(
                "IsOneOfWithDefault<T>(this IAssertionSource<T> source, T fallback, [CallerArgumentExpression(nameof(fallback))] string? fallbackExpression = null, params T[] alternatives)");

            // Edge 5: InlineMethodBody path. The same emit ordering applies when
            // the body is inlined (not delegated through a stored helper).
            await Assert.That(mainFile).Contains(
                "StartsWithAny(this IAssertionSource<string> source, string prefix, [CallerArgumentExpression(nameof(prefix))] string? prefixExpression = null, params string[] suffixes)");

            // Edge 6: params-only. Byte-identical to the pre-fix shape used by
            // IsIn/IsNotIn in production. No diagnostic parameter is emitted at
            // all because the params parameter itself cannot be auto-supplied,
            // and there is no preceding non-params parameter that could.
            await Assert.That(mainFile).Contains(
                "ContainsExactly(this IAssertionSource<string> source, params string[] required)");
            await Assert.That(mainFile).DoesNotContain("requiredExpression");

            // Structural gate: parse the emitted code as C# and fail on any error
            // diagnostic. This is the regression sentinel for CS0231 plus any other
            // emit defect (mis-paired brackets, invalid generic argument lists, etc.)
            // that a content-only assertion cannot see.
            await CompileChecker.AssertNoErrors(generatedFiles);
        });

    [Test]
    public Task MethodOnConcreteNonSealedReceiver() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "MethodOnConcreteNonSealedReceiver.cs"),
        async generatedFiles =>
        {
            await Assert.That(generatedFiles).Count().IsEqualTo(1);

            var mainFile = generatedFiles.First();
            await Assert.That(mainFile).IsNotNull();

            // The generated extension method must declare a single type parameter (T from the
            // source method) and target the exact receiver type. Prepending the covariant
            // receiver-type parameter (TActual) for this shape produces a two-type-parameter
            // signature that callers cannot satisfy via partial type-argument specification,
            // breaking call sites like .HasItem<int>(42) with CS1929.
            await Assert.That(mainFile).Contains("HasItem<T>(this IAssertionSource<TUnit.Assertions.Tests.TestData.MethodOnConcreteNonSealedReceiver> source");
            await Assert.That(mainFile).DoesNotContain("HasItem<TActual, T>");
            await Assert.That(mainFile).DoesNotContain("where TActual :");
        });

    [Test]
    public Task DocumentedMethods() => RunTest(
        Path.Combine(Git.TestsDirectory.FullName,
            "TUnit.Assertions.SourceGenerator.Tests",
            "TestData",
            "DocumentedMethodAssertion.cs"),
        async generatedFiles =>
        {
            // One file per containing type: the public, nested, internal and file-local classes.
            await Assert.That(generatedFiles).Count().IsEqualTo(4);

            var allFiles = string.Join(Environment.NewLine, generatedFiles);
            const string pathFilter = " path=\"/*[not(self::returns) and not(self::param[@name='value'])]\"/>";

            // Edge 1: a documented method inherits its documentation through its documentation ID.
            // The path filter drops <returns>, which describes the source method's bool, not the
            // returned assertion, and the <param> of the receiver, which the extension renames to source.
            await Assert.That(allFiles).Contains(
                "    /// <inheritdoc cref=\"M:TUnit.Assertions.Tests.TestData.DocumentedMethodAssertions.IsMultipleOf(System.Int32,System.Int32)\"" + pathFilter);

            // Edge 2: overloads get distinct IDs, so each inherits its own documentation.
            await Assert.That(allFiles).Contains(
                "    /// <inheritdoc cref=\"M:TUnit.Assertions.Tests.TestData.DocumentedMethodAssertions.IsMultipleOf(System.Int64,System.Int64)\"" + pathFilter);

            // Edge 3: generic methods use the ID syntax for method type parameters, not cref syntax.
            await Assert.That(allFiles).Contains(
                "    /// <inheritdoc cref=\"M:TUnit.Assertions.Tests.TestData.DocumentedMethodAssertions.IsSameValueAs``1(``0,``0)\"" + pathFilter);

            // Edge 4: a public method resolves from a package whatever its containing type: file-local,
            // internal or private nested. The file-local type is named as in the XML documentation file,
            // and the path names the receiver as the source method does.
            await Assert.That(allFiles).Contains(
                "    /// <inheritdoc cref=\"M:TUnit.Assertions.Tests.TestData.FileLocalDocumentedAssertions.IsTrimmed(System.String)\" path=\"/*[not(self::returns) and not(self::param[@name='text'])]\"/>");
            await Assert.That(allFiles).Contains(
                "    /// <inheritdoc cref=\"M:TUnit.Assertions.Tests.TestData.InternalDocumentedAssertions.IsUpperCase(System.String)\"" + pathFilter);
            await Assert.That(allFiles).Contains(
                "    /// <inheritdoc cref=\"M:TUnit.Assertions.Tests.TestData.DocumentedMethodAssertions.NestedAssertions.IsDivisibleByThree(System.Int32)\"" + pathFilter);

            // Edge 5: an undocumented method keeps the placeholder summary.
            await Assert.That(allFiles).Contains("    /// Generated extension method for IsOdd");
            await Assert.That(allFiles).DoesNotContain("Generated extension method for IsMultipleOf");
            await Assert.That(allFiles).DoesNotContain("Generated extension method for IsSameValueAs");
            await Assert.That(allFiles).DoesNotContain("Generated extension method for IsTrimmed");
            await Assert.That(allFiles).DoesNotContain("Generated extension method for IsUpperCase");
            await Assert.That(allFiles).DoesNotContain("Generated extension method for IsDivisibleByThree");

            // Edge 6: a package reference does not expose non-public methods, so a documented internal
            // method keeps the placeholder.
            await Assert.That(allFiles).Contains("    /// Generated extension method for IsPowerOfTwo");
            await Assert.That(allFiles).DoesNotContain("IsPowerOfTwo(System.Int32)");

            // Edge 7: the extension keeps the source parameter names, so inherited <param> docs match.
            await Assert.That(allFiles).Contains("IsMultipleOf(this IAssertionSource<int> source, int factor,");
            await Assert.That(allFiles).Contains("IsSameValueAs<T>(this IAssertionSource<T> source, T other,");

            await CompileChecker.AssertNoErrors(generatedFiles);
        });
}

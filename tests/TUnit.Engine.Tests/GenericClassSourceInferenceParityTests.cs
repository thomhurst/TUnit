using Shouldly;
using TUnit.Engine.Tests.Enums;

namespace TUnit.Engine.Tests;

/// <summary>
/// Generic class type arguments inferred from data sources other than literal rows: method-level and class-level
/// [MethodDataSource] members (#7224, #7597, #7333, #7446), type-free class sources (#7358, #7390), method sources beside
/// no class row (#7362), expanded trailing tuples (#7463), typed and inherited class sources (#7543) and uninferred or
/// constraint-breaking member rows (#7885). Each fixture class runs the same tests with the same outcomes in both
/// modes; the counts were measured in both and pin that parity, including the expected failures.
/// </summary>
public class GenericClassSourceInferenceParityTests(TestMode testMode) : InvokableTestBase(testMode)
{
    [Test]
    [Arguments("7224", "GenericClassInference", 3, 3, 0, 0)]
    [Arguments("7224", "GenericClassInferenceShapes", 9, 9, 0, 0)]
    [Arguments("7597", "AmbiguousMethodSourceClassTests", 2, 0, 2, 0)]
    [Arguments("7597", "BareWrappedReferenceTupleMethodTests", 1, 1, 0, 0)]
    [Arguments("7597", "ConstrainedMethodSourceClassTests", 1, 0, 1, 0)]
    [Arguments("7597", "ExplicitAndInferredWrappedArrayConstructorTests", 2, 2, 0, 0)]
    [Arguments("7597", "ExplicitClassDeferredRowTests", 3, 3, 0, 0)]
    [Arguments("7597", "ExplicitMethodSourceClassTests", 1, 1, 0, 0)]
    [Arguments("7597", "InferredReferenceTupleSpreadClassTests", 2, 2, 0, 0)]
    [Arguments("7597", "InheritedMemberClassInference", 1, 1, 0, 0)]
    [Arguments("7597", "MethodSourceClassInferenceTests", 33, 33, 0, 0)]
    [Arguments("7597", "MethodSourceMethodInferenceTests", 6, 6, 0, 0)]
    [Arguments("7597", "MultipleMethodSourceClassInferenceTests", 4, 4, 0, 0)]
    [Arguments("7597", "NullableMethodSourceClassInferenceTests", 1, 1, 0, 0)]
    [Arguments("7597", "NullableTupleRowExplicitClass", 1, 1, 0, 0)]
    [Arguments("7597", "ReferenceTupleSpreadClassInferenceTests", 1, 1, 0, 0)]
    [Arguments("7597", "ReferenceTupleWrappedRowClassInference", 1, 1, 0, 0)]
    [Arguments("7597", "UninferableMethodSourceClassTests", 1, 0, 1, 0)]
    [Arguments("7597", "WrappedArrayConstructorExplicitAndInferredTests", 2, 2, 0, 0)]
    [Arguments("7597", "WrappedArrayConstructorInferenceTests", 1, 1, 0, 0)]
    [Arguments("7597", "WrappedArrayConstructorNestedOptionalTests", 2, 2, 0, 0)]
    [Arguments("7597", "WrappedArrayConstructorOmittedArrayTests", 1, 1, 0, 0)]
    [Arguments("7597", "WrappedArrayConstructorOmittedOptionalTests", 1, 1, 0, 0)]
    [Arguments("7597", "WrappedArrayConstructorPairInferenceTests", 1, 1, 0, 0)]
    [Arguments("7597", "WrappedArrayConstructorScalarInferenceTests", 1, 1, 0, 0)]
    [Arguments("7597", "WrappedArrayConstructorSuppliedOptionalTests", 5, 5, 0, 0)]
    [Arguments("7597", "WrappedArrayPartialOptionalInferenceTests", 1, 1, 0, 0)]
    [Arguments("7362", "ProbeNoClassRowMixed", 2, 2, 0, 0)]
    [Arguments("7358", "C", 2, 2, 0, 0)]
    [Arguments("7358", "TypedSourceOnly", 1, 1, 0, 0)]
    [Arguments("7358", "UntypedSourceOnly", 1, 1, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowArrayConstraintViolation", 2, 1, 1, 0)]
    [Arguments("7390", "TypeFreeClassRowBesideEmptySourceWithInferringMethodSource", 2, 1, 0, 1)]
    [Arguments("7390", "TypeFreeClassRowBesideInferringSourceWithInferringMethodSource", 2, 2, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowBesideOtherSource", 2, 2, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowConstraintViolation", 2, 1, 1, 0)]
    [Arguments("7390", "TypeFreeClassRowWithCancellationToken", 1, 1, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithCombinedTypedSource", 1, 1, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithGenerateGenericTestAndMethodSource", 2, 2, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithGenerateGenericTestAndTypedSource", 2, 2, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithInferringMethodSource", 1, 1, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithInferringParameterAttribute", 2, 2, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithInferringRowAndMethodSource", 2, 2, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithInferringRowAndTypedSource", 2, 2, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithInvalidGenerateGenericTestAndTypedSource", 2, 1, 1, 0)]
    [Arguments("7390", "TypeFreeClassRowWithTwoCombinedTypedSources", 2, 2, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithTwoInferringMethodSources", 2, 2, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithTwoTypedSources", 2, 2, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithTypedMethodSource", 1, 1, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithTypedSourceAndInferringParameterAttribute", 4, 4, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithTypedSourceAndNonGenericParameter", 1, 1, 0, 0)]
    [Arguments("7390", "TypeFreeClassRowWithUninferableMethodSource", 1, 0, 1, 0)]
    [Arguments("7390", "TypeFreeClassRowWithUninferredMethodSource", 2, 2, 0, 0)]
    [Arguments("7463", "ExcessNonCollectingTuple", 1, 0, 1, 0)]
    [Arguments("7463", "InvalidExpandedTrailingTuple", 1, 1, 0, 0)]
    [Arguments("7463", "ValidExpandedTrailingTuple", 1, 1, 0, 0)]
    [Arguments("7543", "ConstructorScopedTypedMethodRows", 1, 1, 0, 0)]
    [Arguments("7543", "DeclaredTypedSourceMarkedConstructor", 1, 1, 0, 0)]
    [Arguments("7543", "DeclaredTypedSourceThroughConstructor", 1, 1, 0, 0)]
    [Arguments("7543", "DirectDeclaredRowPartition", 2, 2, 0, 0)]
    [Arguments("7543", "DirectMemberMethodRows", 1, 1, 0, 0)]
    [Arguments("7543", "ExplicitCompatibleMethodRows", 1, 1, 0, 0)]
    [Arguments("7543", "ExplicitCompatibleTypedMethodRows", 1, 1, 0, 0)]
    [Arguments("7543", "ExplicitDeclaredAndDeferredRows", 2, 2, 0, 0)]
    [Arguments("7543", "ExplicitDeferredOwnConstructorRows", 1, 1, 0, 0)]
    [Arguments("7543", "ExplicitInheritedDeferredConstructorRows", 1, 1, 0, 0)]
    [Arguments("7543", "ExplicitMatchingLiteralRows", 2, 2, 0, 0)]
    [Arguments("7543", "ExplicitNonemptyConstructorLiteralMethodRows", 1, 1, 0, 0)]
    [Arguments("7543", "ExplicitOnlyDeferredConstructorRows", 1, 1, 0, 0)]
    [Arguments("7543", "ExternalMemberMethodRows", 1, 1, 0, 0)]
    [Arguments("7543", "InferredCompatibleMethodRows", 1, 1, 0, 0)]
    [Arguments("7543", "InferredConstructorLiteralMethodRows", 1, 1, 0, 0)]
    [Arguments("7543", "InheritedConstrainedExternalSource", 1, 1, 0, 0)]
    [Arguments("7543", "InheritedDeclaredRowPartition", 2, 2, 0, 0)]
    [Arguments("7543", "InheritedExternalSource", 1, 1, 0, 0)]
    [Arguments("7543", "InheritedMemberMethodRows", 1, 1, 0, 0)]
    [Arguments("7543", "InheritedMixedSources", 1, 1, 0, 0)]
    [Arguments("7543", "InheritedOpenMethodRows", 1, 1, 0, 0)]
    [Arguments("7543", "InheritedSourceNullArguments", 1, 1, 0, 0)]
    [Arguments("7543", "InheritedTypedSourceMarkedConstructor", 1, 1, 0, 0)]
    [Arguments("7543", "InheritedTypedSourceThroughConstructor", 1, 1, 0, 0)]
    [Arguments("7543", "MultipleConstructorTypesExternalMethodRows", 2, 2, 0, 0)]
    [Arguments("7885", "ClassConstraintUninferredRows", 1, 0, 1, 0)]
    [Arguments("7885", "StructConstraintUninferredRows", 1, 0, 1, 0)]
    [Arguments("7333", "ArgumentsBesideMemberRows", 2, 2, 0, 0)]
    [Arguments("7333", "ExternalNoMethodRows", 1, 1, 0, 0)]
    [Arguments("7333", "OwnNoMethodRows", 1, 1, 0, 0)]
    [Arguments("7333", "OwnTypeParameterRows", 1, 0, 1, 0)]
    [Arguments("7904", "OverloadedUninferredRows", 2, 1, 1, 0)]
    [Arguments("7904", "SingletonTupleWrappedFactory", 1, 1, 0, 0)]
    [Arguments("7904", "InheritedExternalProviderWithMethodSource", 1, 1, 0, 0)]
    [Arguments("7904", "TypeFreeExternalSourceWithUninferredRows", 2, 2, 0, 0)]
    [Arguments("7904", "TypedSourceConstraintViolation", 1, 0, 1, 0)]
    [Arguments("7904", "TypedSourceWithoutGenericParameter", 1, 1, 0, 0)]
    [Arguments("7904", "LooseParamsWithoutCommonType", 1, 0, 1, 0)]
    public async Task Fixture_Class_Runs_The_Same_Tests_In_Both_Modes(string issue, string className, int total, int passed, int failed, int notExecuted)
    {
        await RunTestsWithFilter(
            $"/*/TUnit.TestProject.Bugs._{issue}/{className}/*",
            [
                result => result.ResultSummary.Counters.Total.ShouldBe(total),
                result => result.ResultSummary.Counters.Passed.ShouldBe(passed),
                result => result.ResultSummary.Counters.Failed.ShouldBe(failed),
                result => result.ResultSummary.Counters.NotExecuted.ShouldBe(notExecuted)
            ]);
    }

    [Test]
    public async Task Empty_Declared_Class_Source_Adds_No_Instantiation_Without_Method_Rows()
    {
        // #7899: only C<int>, which [Arguments(1)] infers, runs. Its missing constructor value is #7442's concern.
        await RunTestsWithFilter(
            "/*/TUnit.TestProject.Bugs._7899/EmptyDeclaredClassSource/*",
            [
                result => result.ResultSummary.Counters.Total.ShouldBe(1)
            ]);
    }

    [Test]
    public async Task Loose_Params_Values_Resolve_At_Run_Time_In_Reflection_Mode()
    {
        // Reflection widens (1, 2147483648L) to long in either order and holds a null in object. Source-generated mode
        // cannot infer a generic method from object[] rows and fails each of the three tests by design (#7355).
        var reflection = testMode == TestMode.Reflection;
        await RunTestsWithFilter(
            "/*/TUnit.TestProject.Bugs._7904/LooseParamsValues/*",
            [
                result => result.ResultSummary.Counters.Total.ShouldBe(3),
                result => result.ResultSummary.Counters.Passed.ShouldBe(reflection ? 3 : 0),
                result => result.ResultSummary.Counters.Failed.ShouldBe(reflection ? 0 : 3)
            ]);
    }

    /// <summary>
    /// The remaining #7543 differences, pinned per mode so a change to either is noticed. None fails: source-generated
    /// mode shows an empty SkipIfEmpty own-class member's inferred instantiation as a skipped test, and reflection mode
    /// also runs an explicit [GenerateGenericTest] instantiation built from an assignable literal class row or a
    /// private base-class member. Tracked in #7903.
    /// </summary>
    [Test]
    [Arguments("DirectEmptyDeclaredRowPartition", 2, 1, 0, 1, 1, 1, 0, 0)]
    [Arguments("ExplicitEmptyConstructorLiteralMethodRows", 1, 1, 0, 0, 3, 2, 0, 1)]
    [Arguments("ExplicitEmptyConstructorProviderMethodRows", 1, 1, 0, 0, 3, 2, 0, 1)]
    [Arguments("ExplicitEmptyDeclaredRowPartition", 2, 1, 0, 1, 3, 2, 0, 1)]
    [Arguments("InheritedEmptyDeclaredRowPartition", 2, 1, 0, 1, 1, 1, 0, 0)]
    [Arguments("InheritedPrivateRowSource", 1, 1, 0, 0, 2, 2, 0, 0)]
    public async Task Remaining_Partition_Differences_Are_Pinned(string className,
        int generatedTotal, int generatedPassed, int generatedFailed, int generatedNotExecuted,
        int reflectionTotal, int reflectionPassed, int reflectionFailed, int reflectionNotExecuted)
    {
        var reflection = testMode == TestMode.Reflection;
        await RunTestsWithFilter(
            $"/*/TUnit.TestProject.Bugs._7543/{className}/*",
            [
                result => result.ResultSummary.Counters.Total.ShouldBe(reflection ? reflectionTotal : generatedTotal),
                result => result.ResultSummary.Counters.Passed.ShouldBe(reflection ? reflectionPassed : generatedPassed),
                result => result.ResultSummary.Counters.Failed.ShouldBe(reflection ? reflectionFailed : generatedFailed),
                result => result.ResultSummary.Counters.NotExecuted.ShouldBe(reflection ? reflectionNotExecuted : generatedNotExecuted)
            ]);
    }
}

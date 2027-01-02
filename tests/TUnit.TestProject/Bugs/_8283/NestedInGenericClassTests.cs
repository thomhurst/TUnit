using TUnit.TestProject.Attributes;

namespace TUnit.TestProject.Bugs._8283;

// Hooks and static data source properties in classes nested in a generic class used to generate code that names
// the outer type parameter, which does not compile (CS0246).
public class GenericOuter<T>
{
    public class WithStatic
    {
        [Arguments("injected")]
        public static string? Value { get; set; }
    }

    // Static state belongs to the closed type, so the counts only change when the hooks run on that type.
    public abstract class HooksBase
    {
        protected static int BeforeClassCount { get; private set; }
        protected int BeforeTestCount { get; private set; }

        [Before(Class)]
        public static void BeforeClass() => BeforeClassCount++;

        [Before(Test)]
        public void BeforeTest() => BeforeTestCount++;
    }

    public abstract class HooksBase<TInner>
    {
        protected static int BeforeClassCount { get; private set; }
        protected int BeforeTestCount { get; private set; }

        [Before(Class)]
        public static void BeforeClass() => BeforeClassCount++;

        [Before(Test)]
        public void BeforeTest() => BeforeTestCount++;
    }

    // Only reflection mode discovers tests declared in a class nested in an open generic class.
    // Source-generated mode has to compile the hooks all the same.
    [EngineTest(ExpectedResult.Pass)]
    [GenerateGenericTest(typeof(int))]
    public class WithHooks : HooksBase
    {
        private int _ownBeforeTestCount;

        [Before(Test)]
        public void OwnBeforeTest() => _ownBeforeTestCount++;

        [Test]
        public async Task Hooks_run_once_on_the_closed_type()
        {
            await Assert.That(typeof(T)).IsEqualTo(typeof(int));
            await Assert.That(BeforeTestCount).IsEqualTo(1);
            await Assert.That(_ownBeforeTestCount).IsEqualTo(1);
        }
    }
}

[EngineTest(ExpectedResult.Pass)]
public class InheritedNestedHooksTests : GenericOuter<string>.HooksBase
{
    [Test]
    public async Task Hooks_run_once_on_the_closed_base()
    {
        await Assert.That(BeforeClassCount).IsEqualTo(1);
        await Assert.That(BeforeTestCount).IsEqualTo(1);
    }
}

[EngineTest(ExpectedResult.Pass)]
public class InheritedNestedGenericHooksTests : GenericOuter<int>.HooksBase<string>
{
    [Test]
    public async Task Hooks_run_once_on_the_closed_base()
    {
        await Assert.That(BeforeClassCount).IsEqualTo(1);
        await Assert.That(BeforeTestCount).IsEqualTo(1);
    }
}

[EngineTest(ExpectedResult.Pass)]
public class InheritedNestedStaticPropertyTests : GenericOuter<int>.WithStatic
{
    [Test]
    public async Task Static_property_is_initialised_on_the_closed_base()
    {
        await Assert.That(Value).IsEqualTo("injected");
    }
}

namespace TUnit.UnitTests;

public class UnrelatedStaticPropertyFailureTests
{
    // Reflection mode's assembly scan finds the failing class below although no test uses it.
    // Before the failure was isolated it ended the session, so no test in this assembly ran.
    [Test]
    public async Task A_Failing_Static_Source_On_An_Unused_Class_Does_Not_Stop_The_Session()
    {
        await Assert.That(ThrowingSourceAttribute.Calls).IsEqualTo(SourceRegistrar.IsEnabled ? 0 : 1);
        // Other static properties of the same class are still initialized.
        await Assert.That(UnusedFailingFixture.Healthy).IsEqualTo(SourceRegistrar.IsEnabled ? null : "healthy");
    }

    public sealed class ThrowingSourceAttribute : Attribute, IDataSourceAttribute
    {
        private static readonly SessionCounter _calls = new();
        public static int Calls => _calls.Value;
        public bool SkipIfEmpty { get; set; }
        public bool DeferEnumeration { get; set; }

        public IAsyncEnumerable<Func<Task<object?[]?>>> GetDataRowsAsync(DataGeneratorMetadata metadata)
        {
            _calls.Increment();
            throw new InvalidOperationException("This source always fails.");
        }
    }
}

public class UnusedFailingFixture
{
    [UnrelatedStaticPropertyFailureTests.ThrowingSource]
    public static string? Failing { get; set; }

    [DirectValueSource("healthy")]
    public static string? Healthy { get; set; }
}

public class UnusedHelperStaticPropertyTests
{
    [Test]
    public async Task A_Throwing_Attribute_Does_Not_Affect_Another_Static_Of_Its_Class()
        => await Assert.That(UnusedHelperBesideThrowingAttribute.Value).IsEqualTo("ready");

    [Test]
    public async Task A_Throwing_Attribute_Does_Not_Hide_The_Statics_Of_Other_Unused_Classes()
    {
        var failures = new List<Exception>();
        var properties = StaticPropertyReflectionInitializer.GetExportedStaticProperties((_, ex) => failures.Add(ex)).ToList();

        await Assert.That(properties).Contains(typeof(UnusedHelper).GetProperty(nameof(UnusedHelper.Value))!);
        await Assert.That(failures).IsNotEmpty();
    }
}

public class UnusedHelper
{
    [Arguments("ready")]
    public static string? Value { get; set; }
}

public class UnusedHelperBesideThrowingAttribute
{
    [Arguments("ready")]
    public static string? Value { get; set; }

    [ThrowsWhenCreated]
    public static string? Other { get; set; }
}

public class UnusedClassWithThrowingAttribute
{
    [ThrowsWhenCreated]
    public static string? Value { get; set; }
}

public sealed class ThrowsWhenCreatedAttribute : Attribute
{
    public ThrowsWhenCreatedAttribute() => throw new NotSupportedException();
}

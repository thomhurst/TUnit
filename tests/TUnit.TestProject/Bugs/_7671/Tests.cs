namespace TUnit.TestProject.Bugs._7671;

// Collecting the filter attributes of a generic constraint failure must not construct unrelated
// data-source attributes: a throwing constructor would replace the constraint error.
[GenerateGenericTest(typeof(string))]
[Category("Issue7671Public")]
[Property("Issue7671Scope", "Public")]
public class InvalidPublicCategoryClass<T> where T : struct
{
    [Test]
    [ThrowingSource]
    public void Run() { }
}

public class PrivateCategoryContainer
{
    // The generated source cannot name private attributes, so source-generated discovery
    // reads them from metadata at run time.
    private sealed class PrivateCategoryAttribute(string category) : CategoryAttribute(category);

    private sealed class PrivatePropertyAttribute(string value) : PropertyAttribute("Issue7671Scope", value);

    [GenerateGenericTest(typeof(string))]
    [PrivateProperty("Private")]
    public class InvalidPrivateCategoryClass<T> where T : struct
    {
        [Test]
        [PrivateCategory("Issue7671Private")]
        [ThrowingSource]
        public void Run() { }
    }

    public abstract class OverriddenBase
    {
        // Only the overridden method declares this category; the test method inherits it.
        [PrivateCategory("Issue7671Inherited")]
        public virtual void Run() { }
    }

    [GenerateGenericTest(typeof(string))]
    public class InvalidOverrideClass<T> : OverriddenBase where T : struct
    {
        [Test]
        [ThrowingSource]
        public override void Run() { }
    }
}

public sealed class ThrowingSourceAttribute : UntypedDataSourceGeneratorAttribute
{
    public ThrowingSourceAttribute() => throw new InvalidOperationException("Issue7671 source constructor invoked");

    protected override IEnumerable<Func<object?[]?>> GenerateDataSources(DataGeneratorMetadata dataGeneratorMetadata)
        => [];
}

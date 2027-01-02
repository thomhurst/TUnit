namespace TUnit.TestProject.Library.Bugs.NumericStringArguments;

#if NET
// String rows for numeric parameters, inherited from another assembly, are converted at runtime.
public abstract class NumericStringArgumentsBase
{
    [Test]
    [Arguments("42")]
    public void IntFromString(int value)
    {
        if (value != 42)
        {
            throw new InvalidOperationException($"Expected 42 but got {value}");
        }
    }

    [Test]
    [Arguments("1.5")]
    public void DoubleFromString(double value)
    {
        if (value != 1.5)
        {
            throw new InvalidOperationException($"Expected 1.5 but got {value}");
        }
    }

    [Test]
    [Arguments("a")]
    public void CharFromString(char value)
    {
        if (value != 'a')
        {
            throw new InvalidOperationException($"Expected 'a' but got '{value}'");
        }
    }

    // TUnit0001 rejects these rows in user code. With it suppressed they must still bind as in
    // reflection mode: the string array is one argument, converted element by element.
#pragma warning disable TUnit0001
    [Test]
    [Arguments(0, new string[] { "1", "2" })]
    public void IntArrayFromStringsAfterMarker(int marker, int[] values)
    {
        if (marker != 0 || !values.SequenceEqual([1, 2]))
        {
            throw new InvalidOperationException($"Expected 0 and [1, 2] but got {marker} and [{string.Join(", ", values)}]");
        }
    }

    [Test]
    [Arguments(new object[] { new string[] { "1", "2", "3" } })]
    public void IntArrayFromStringsWithOptional(int[] values, int other = 99)
    {
        if (!values.SequenceEqual([1, 2, 3]) || other != 99)
        {
            throw new InvalidOperationException($"Expected [1, 2, 3] and 99 but got [{string.Join(", ", values)}] and {other}");
        }
    }
#pragma warning restore TUnit0001
}

// Close the fixture over decimal in the consuming project so this shared library
// does not register decimal converters in the source generator test host.
public abstract class DecimalStringArgumentsBase<T>
{
    [Test]
    [Arguments("1.5")]
    public void DecimalFromString(T value)
    {
        if (value is not 1.5m)
        {
            throw new InvalidOperationException($"Expected 1.5 but got {value}");
        }
    }

    [Test]
    [Arguments("1e2")]
    public void DecimalExponentFromString(T value)
    {
        if (value is not 100m)
        {
            throw new InvalidOperationException($"Expected 100 but got {value}");
        }
    }

#pragma warning disable TUnit0001
    [Test]
    [Arguments(0, new object[] { new string[] { "1.5", "1e2" } })]
    public void DecimalJaggedArrayFromStrings(int marker, T[][] values)
    {
        if (values is not [[1.5m, 100m]])
        {
            throw new InvalidOperationException($"Unexpected {values.Length} inner arrays");
        }
    }
#pragma warning restore TUnit0001
}
#endif

namespace TUnit.TestProject.Library.Bugs.NullableNumericStringArguments;

#if NET
// String rows for parsable parameters, inherited from another assembly, are converted at runtime.
public abstract class NullableNumericStringArgumentsBase
{
    [Test]
    [Arguments("42")]
    public void IntFromString(int? value)
    {
        if (value != 42)
        {
            throw new InvalidOperationException($"Expected 42 but got {value}");
        }
    }

    [Test]
    [Arguments("1.5")]
    public void DoubleFromString(double? value)
    {
        if (value != 1.5)
        {
            throw new InvalidOperationException($"Expected 1.5 but got {value}");
        }
    }

    [Test]
    [Arguments(null)]
    public void NullInt(int? value)
    {
        if (value is not null)
        {
            throw new InvalidOperationException($"Expected null but got {value}");
        }
    }

    [Test]
    [Arguments("00000000-0000-0000-0000-000000000000")]
    public void GuidFromString(System.Guid? value)
    {
        if (value != System.Guid.Empty)
        {
            throw new InvalidOperationException($"Expected empty guid but got {value}");
        }
    }

    // TUnit0001 rejects these rows in user code. With it suppressed they must still bind as in
    // reflection mode.
#pragma warning disable TUnit0001
    [Test]
    [Arguments("Friday")]
    public void EnumFromString(DayOfWeek value)
    {
        if (value != DayOfWeek.Friday)
        {
            throw new InvalidOperationException($"Expected Friday but got {value}");
        }
    }

    [Test]
    [Arguments("Friday")]
    public void NullableEnumFromString(DayOfWeek? value)
    {
        if (value != DayOfWeek.Friday)
        {
            throw new InvalidOperationException($"Expected Friday but got {value}");
        }
    }

    [Test]
    [Arguments(0, new string[] { "42" })]
    public void NullableIntArrayFromStrings(int marker, int?[] values)
    {
        if (marker != 0 || !values.SequenceEqual([42]))
        {
            throw new InvalidOperationException($"Expected 0 and [42] but got {marker} and [{string.Join(", ", values)}]");
        }
    }

    [Test]
    [Arguments(new object[] { new string[] { "00000000-0000-0000-0000-000000000000" } })]
    public void NullableGuidArrayFromStringsWithOptional(System.Guid?[] values, int other = 99)
    {
        if (!values.SequenceEqual([System.Guid.Empty]) || other != 99)
        {
            throw new InvalidOperationException($"Expected [empty guid] and 99 but got [{string.Join(", ", values)}] and {other}");
        }
    }

    [Test]
    [Arguments(0, new object[] { null, new string[] { "42", null } })]
    public void NullableIntJaggedArrayFromStrings(int marker, int?[][] values)
    {
        if (values is not [null, [42, null]])
        {
            throw new InvalidOperationException($"Unexpected {marker} and {values.Length} inner arrays");
        }
    }

    [Test]
    [Arguments(0, new object[] { new string[] { "00000000-0000-0000-0000-000000000000" } })]
    public void NullableGuidJaggedArrayFromStrings(int marker, System.Guid?[][] values)
    {
        if (values is not [[{ } value]] || value != System.Guid.Empty)
        {
            throw new InvalidOperationException($"Unexpected {marker} and {values.Length} inner arrays");
        }
    }

    [Test]
    [Arguments(0, new object[] { new string[] { "a" } })]
    public void CharJaggedArrayFromStrings(int marker, char[][] values)
    {
        if (values is not [['a']])
        {
            throw new InvalidOperationException($"Unexpected {marker} and {values.Length} inner arrays");
        }
    }

    [Test]
    [Arguments(0, new object[] { new string[] { "Friday" } })]
    public void EnumJaggedArrayFromStrings(int marker, DayOfWeek[][] values)
    {
        if (values is not [[DayOfWeek.Friday]])
        {
            throw new InvalidOperationException($"Unexpected {marker} and {values.Length} inner arrays");
        }
    }

    [Test]
    [Arguments(new object[] { new object[] { new string[] { "42" } } })]
    public void IntJaggedArrayFromStringsWithOptional(int[][] values, int other = 99)
    {
        if (values is not [[42]] || other != 99)
        {
            throw new InvalidOperationException($"Unexpected {values.Length} inner arrays and {other}");
        }
    }
#pragma warning restore TUnit0001
}

// The parameter type is only known in the consuming project, which has to convert its strings.
public abstract class GenericStringArgumentsBase<T>
{
    [Test]
    [Arguments("42")]
    public void FromString(T value)
    {
        if (value?.ToString() != "42")
        {
            throw new InvalidOperationException($"Expected 42 but got {value}");
        }
    }
}
#endif

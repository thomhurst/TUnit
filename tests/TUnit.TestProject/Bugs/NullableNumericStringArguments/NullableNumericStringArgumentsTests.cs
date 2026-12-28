#if NET
using System.Diagnostics.CodeAnalysis;
using TUnit.TestProject.Attributes;
using TUnit.TestProject.Library.Bugs.NullableNumericStringArguments;

namespace TUnit.TestProject.Bugs.NullableNumericStringArguments;

[EngineTest(ExpectedResult.Pass)]
[InheritsTests]
public class NullableNumericStringArgumentsTests : NullableNumericStringArgumentsBase;

[EngineTest(ExpectedResult.Pass)]
[InheritsTests]
public class ParsableStructStringArgumentsTests : GenericStringArgumentsBase<ParsableStruct?>;

[EngineTest(ExpectedResult.Pass)]
[InheritsTests]
public class ParsableClassStringArgumentsTests : GenericStringArgumentsBase<ParsableClass>;

[EngineTest(ExpectedResult.Pass)]
[InheritsTests]
public class IntStringArgumentsTests : GenericStringArgumentsBase<int>;

// Only the inherited rows above parse these types, so Native AOT trims Parse unless a converter calls it.
public readonly struct ParsableStruct(string text) : IParsable<ParsableStruct>
{
    public static ParsableStruct Parse(string s, IFormatProvider? provider) => new(s);

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out ParsableStruct result)
    {
        result = s is null ? default : new ParsableStruct(s);
        return s is not null;
    }

    public override string ToString() => text;
}

public sealed class ParsableClass(string text) : IParsable<ParsableClass>
{
    public static ParsableClass Parse(string s, IFormatProvider? provider) => new(s);

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, [MaybeNullWhen(false)] out ParsableClass result)
    {
        result = s is null ? null : new ParsableClass(s);
        return s is not null;
    }

    public override string ToString() => text;
}
#endif

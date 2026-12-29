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

[EngineTest(ExpectedResult.Pass)]
[InheritsTests]
public class InheritedParseStringArgumentsTests : GenericStringArgumentsBase<InheritedParse>;

[EngineTest(ExpectedResult.Pass)]
[InheritsTests]
public class BaseTypedParseStringArgumentsTests : GenericStringArgumentsBase<BaseTypedParse>;

// Not inherited from another assembly. Uses its own types so the rows above cannot root their Parse.
[EngineTest(ExpectedResult.Pass)]
public class DeclaredInheritedParseStringArgumentsTests
{
    [Test]
    [Arguments("42")]
    public async Task FromString(DeclaredInheritedParse value)
    {
        await Assert.That(value.ToString()).IsEqualTo("42");
    }

    [Test]
    [Arguments("42")]
    public async Task HidingParseWins(HidingParse value)
    {
        await Assert.That(value.ToString()).IsEqualTo("hiding 42");
    }
}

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

public abstract class SelfParsable<TSelf> : IParsable<TSelf> where TSelf : SelfParsable<TSelf>, new()
{
    private string? _text;

    public static TSelf Parse(string s, IFormatProvider? provider) => new() { _text = s };

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, [MaybeNullWhen(false)] out TSelf result)
    {
        result = s is null ? null : Parse(s, provider);
        return s is not null;
    }

    public override string? ToString() => _text;
}

public sealed class InheritedParse : SelfParsable<InheritedParse>;

public sealed class DeclaredInheritedParse : SelfParsable<DeclaredInheritedParse>;

// Parse is declared to return the base type, but creates the derived one.
public abstract class BaseTypedParseBase(string text)
{
    public static BaseTypedParseBase Parse(string s, IFormatProvider? provider) => new BaseTypedParse(s);

    public override string ToString() => text;
}

public sealed class BaseTypedParse(string text) : BaseTypedParseBase(text), IParsable<BaseTypedParse>
{
    static BaseTypedParse IParsable<BaseTypedParse>.Parse(string s, IFormatProvider? provider) => new(s);

    static bool IParsable<BaseTypedParse>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, [MaybeNullWhen(false)] out BaseTypedParse result)
    {
        result = s is null ? null : new BaseTypedParse(s);
        return s is not null;
    }
}

public abstract class HiddenParse(string text)
{
    public static HiddenParse Parse(string s, IFormatProvider? provider) => new HidingParse("hidden " + s);

    public override string ToString() => text;
}

public sealed class HidingParse(string text) : HiddenParse(text), IParsable<HidingParse>
{
    public static new HidingParse Parse(string s, IFormatProvider? provider) => new("hiding " + s);

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, [MaybeNullWhen(false)] out HidingParse result)
    {
        result = s is null ? null : Parse(s, provider);
        return s is not null;
    }
}
#endif

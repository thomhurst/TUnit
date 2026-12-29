using TUnit.Mocks;

namespace TUnit.Mocks.SharedMocks.LegacyTargetLib;

public interface ILegacyParser
{
    string Name();

    int Parse(ReadOnlySpan<char> text);

    int ParseAt(int offset, ReadOnlySpan<char> text);
}

public interface ILegacyConverter<T>
{
    int Convert(T value, ReadOnlySpan<char> format);

    TResult Map<TResult>(T value, ReadOnlySpan<char> format);
}

public static class LegacyMocks
{
    public static object CreateParser() => ILegacyParser.Mock();

    public static object CreateConverter() => ILegacyConverter<int>.Mock();
}

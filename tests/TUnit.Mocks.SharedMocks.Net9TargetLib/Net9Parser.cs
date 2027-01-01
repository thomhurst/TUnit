using TUnit.Mocks;

namespace TUnit.Mocks.SharedMocks.Net9TargetLib;

public interface INet9Parser
{
    string Name();

    int Parse(ReadOnlySpan<char> text);

    int ParseAt(int offset, ReadOnlySpan<char> text);
}

public interface INet9Converter<T>
{
    int Convert(T value, ReadOnlySpan<char> format);

    TResult Map<TResult>(T value, ReadOnlySpan<char> format);
}

public interface INet9Consumer
{
    int Consume<T>(int id, T value) where T : allows ref struct;
}

public static class Net9Mocks
{
    public static object CreateParser() => INet9Parser.Mock();

    public static object CreateConverter() => INet9Converter<int>.Mock();

    public static object CreateConsumer() => INet9Consumer.Mock();

    /// <summary>Sets up and calls mocks inside this net9.0 assembly.</summary>
    public static (int Parsed, int Missed, int Consumed) Run()
    {
        var parser = INet9Parser.Mock();
        parser.ParseAt(2).Returns(8);
        var consumer = INet9Consumer.Mock();
        consumer.Consume<int>(1).Returns(6);

        return (parser.Object.ParseAt(2, "text"), parser.Object.ParseAt(3, "text"), consumer.Object.Consume(1, 42));
    }
}

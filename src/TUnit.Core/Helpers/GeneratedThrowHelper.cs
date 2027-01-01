using System.ComponentModel;
using System.Globalization;

namespace TUnit.Core.Helpers;

/// <summary>
/// Checks argument counts for generated test invokers and builds the failures they raise. The generated
/// <c>__Invoke</c> method of every parameterised test used to carry its own interpolated string for
/// this, which the compiler had to bind, lower and emit once per test; sharing one method keeps a
/// single copy of the message construction in TUnit.Core instead.
/// </summary>
/// <remarks>
/// <para>
/// A method of fixed arity accepts one count, so its invoker calls <see cref="EnsureArgumentCount"/>
/// and carries no branch of its own.
/// </para>
/// <para>
/// The other methods <em>return</em> the exception rather than throwing it. They serve invokers that
/// switch over the count, where the generated code needs a <c>throw</c> statement: a helper that only
/// throws cannot end a <c>switch</c> section or a value-returning method (<c>[DoesNotReturn]</c> does
/// not affect C# reachability analysis, so the generated code would not compile).
/// </para>
/// <para>
/// This type exists for generated code only. The message text is part of TUnit's observable
/// behaviour and is also produced by <c>ReflectionTestDataCollector</c> in reflection mode, so the
/// two must stay identical.
/// </para>
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class GeneratedThrowHelper
{
    /// <summary>
    /// Throws the <see cref="ArgumentCount"/> failure unless a test method of fixed arity was handed
    /// exactly the number of arguments it takes.
    /// </summary>
    /// <param name="args">The arguments supplied.</param>
    /// <param name="expected">The number of arguments the method takes.</param>
    public static void EnsureArgumentCount(object?[] args, int expected)
    {
        if (args.Length != expected)
        {
            throw ArgumentCount(expected, args.Length);
        }
    }

    /// <summary>
    /// The failure for a test method of fixed arity that was handed the wrong number of arguments.
    /// </summary>
    /// <param name="expected">The number of arguments the method takes.</param>
    /// <param name="actual">The number of arguments supplied.</param>
    /// <returns>The exception for the caller to throw.</returns>
    public static ArgumentException ArgumentCount(int expected, int actual)
        => new($"Expected exactly {expected.ToString(CultureInfo.InvariantCulture)} argument{(expected == 1 ? "" : "s")}, but got {actual.ToString(CultureInfo.InvariantCulture)}");

    /// <summary>
    /// The failure for a test method with a trailing array or <c>params</c> parameter that was
    /// handed fewer arguments than its required parameters.
    /// </summary>
    /// <param name="minimum">The number of required parameters.</param>
    /// <param name="actual">The number of arguments supplied.</param>
    /// <returns>The exception for the caller to throw.</returns>
    public static ArgumentException ArgumentCountAtLeast(int minimum, int actual)
        => new($"Expected at least {minimum.ToString(CultureInfo.InvariantCulture)} argument{(minimum == 1 ? "" : "s")}, but got {actual.ToString(CultureInfo.InvariantCulture)}");

    /// <summary>
    /// The failure for a test method with optional parameters that was handed an argument count
    /// outside the range it accepts.
    /// </summary>
    /// <param name="minimum">The number of required parameters.</param>
    /// <param name="maximum">The number of declared parameters.</param>
    /// <param name="actual">The number of arguments supplied.</param>
    /// <returns>The exception for the caller to throw.</returns>
    public static ArgumentException ArgumentCountBetween(int minimum, int maximum, int actual)
        => new($"Expected between {minimum.ToString(CultureInfo.InvariantCulture)} and {maximum.ToString(CultureInfo.InvariantCulture)} arguments, but got {actual.ToString(CultureInfo.InvariantCulture)}");
}

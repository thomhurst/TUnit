namespace TUnit.TestProject;

/// <summary>
/// Intentionally failing fixtures: each data row carries an argument count the test method does
/// not accept — too few for the fixed-arity test, too many for the optional-parameter one — so the
/// invoker must reject the row. The message is part of TUnit's observable behaviour: it is what a
/// user sees and asserts on. The two execution modes word it differently (reflection names the
/// missing parameter or the exact count; generated code counts arguments or reports the accepted
/// range), and TUnit.Engine.Tests.ArgumentCountMismatchTests pins the exact text per mode.
/// </summary>
public class ArgumentCountMismatchTests
{
    // The wrong argument count is the point of these fixtures, so the analyzer that catches it
    // at compile time has nothing to warn us about here.
#pragma warning disable TUnit0001, TUnit0050

    [Test]
    [Arguments(1)]
    public void Fixed_Arity_Too_Few_Arguments(int first, int second)
    {
        _ = first + second;
    }

    [Test]
    [Arguments(1, 2, 3)]
    public void Optional_Parameter_Too_Many_Arguments(int first, int second = 2)
    {
        _ = first + second;
    }

#pragma warning restore TUnit0001, TUnit0050
}

namespace TUnit.TestProject;

/// <summary>
/// Intentionally failing fixtures: each data row carries fewer values than the test method needs,
/// so the invoker must reject the row. The message is part of TUnit's observable behaviour — it is
/// what a user sees and asserts on — and both execution modes must produce the same text.
/// Covered end to end by TUnit.Engine.Tests.ArgumentCountMismatchTests.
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

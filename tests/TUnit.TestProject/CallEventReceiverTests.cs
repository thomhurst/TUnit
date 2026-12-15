using System.Runtime.CompilerServices;
using TUnit.Core.Interfaces;

namespace TUnit.TestProject;

public class CallEventReceiverTests : IFirstTestInAssemblyEventReceiver
{
    // A persistent test host invokes the assembly hooks once for each run.
    private static readonly ConditionalWeakTable<AssemblyHookContext, InvocationCounts> Counts = new();

    private sealed class InvocationCounts
    {
        public int BeforeAssembly;
        public int FirstTestInAssembly;
    }

    [Test]
    public async Task Test1()
    {
        var result = true;
        await Assert.That(result).IsTrue();
    }

    [Test]
    public async Task Test2()
    {
        var result = true;
        await Assert.That(result).IsTrue();
    }

    [Before(Assembly)]
    public static async Task Before_assembly(AssemblyHookContext context)
    {
        var invoked = Interlocked.Increment(ref Counts.GetOrCreateValue(context).BeforeAssembly);

        Console.WriteLine($@"Before Assembly = {invoked}");

        await Assert.That(invoked).IsEqualTo(1);
    }

    public async ValueTask OnFirstTestInAssembly(AssemblyHookContext context, TestContext testContext, CancellationToken cancellationToken)
    {
        var invoked = Interlocked.Increment(ref Counts.GetOrCreateValue(context).FirstTestInAssembly);

        Console.WriteLine($@"OnFirstTestInAssembly = {invoked}");

        await Assert.That(invoked).IsEqualTo(1);
    }

    public int Order => 0;
}

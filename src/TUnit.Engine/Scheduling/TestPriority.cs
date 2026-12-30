using TUnit.Core;
using TUnit.Core.Enums;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Represents the priority of a test for ordering purposes
/// </summary>
internal readonly record struct TestPriority : IComparable<TestPriority>
{
    public Priority Priority { get; }
    public int Order { get; }

    public TestPriority(Priority priority, int order)
    {
        Priority = priority;
        Order = order;
    }

    internal static TestPriority ForAdmission(AbstractExecutableTest test)
    {
        // A test can carry more than one [NotInParallel] constraint; TestGroupingService merges
        // them and keeps the earliest Order, so admission must agree with it.
        var order = NotInParallelConstraint.DefaultOrder;
        var declared = false;
        foreach (var constraint in test.Context.ParallelConstraints)
        {
            if (constraint is not NotInParallelConstraint keyed)
            {
                continue;
            }

            order = declared ? Math.Min(order, keyed.Order) : keyed.Order;
            declared = true;
        }

        return new TestPriority(test.Context.ExecutionPriority, order);
    }

    public int CompareTo(TestPriority other)
    {
        var priorityComparison = ((int)other.Priority).CompareTo((int)Priority);
        if (priorityComparison != 0)
        {
            return priorityComparison;
        }

        return Order.CompareTo(other.Order);
    }
}

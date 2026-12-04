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
        foreach (var constraint in test.Context.ParallelConstraints)
        {
            if (constraint is NotInParallelConstraint keyed)
            {
                return new TestPriority(test.Context.ExecutionPriority, keyed.Order);
            }
        }

        return new TestPriority(test.Context.ExecutionPriority, NotInParallelConstraint.DefaultOrder);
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

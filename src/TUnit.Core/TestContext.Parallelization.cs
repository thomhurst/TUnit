using TUnit.Core.Enums;
using TUnit.Core.Interfaces;

namespace TUnit.Core;

public partial class TestContext
{
    internal IReadOnlyList<IParallelConstraint> ParallelConstraints => _parallelConstraints == null
        ? Array.Empty<IParallelConstraint>()
        : _parallelConstraints;

    internal Priority ExecutionPriority { get; set; } = Priority.Normal;

    IReadOnlyList<IParallelConstraint> ITestParallelization.Constraints => ParallelConstraints;
    Priority ITestParallelization.ExecutionPriority
    {
        get => ExecutionPriority;
        set => ExecutionPriority = value;
    }
    IParallelLimit? ITestParallelization.Limiter => ParallelLimiter;

    void ITestParallelization.AddConstraint(IParallelConstraint constraint)
    {
        if (constraint != null)
        {
            _parallelConstraints ??= [];
            _parallelConstraints.Add(constraint);
        }
    }

    internal void ClearParallelConstraints()
    {
        _parallelConstraints?.Clear();
    }

    internal void RemoveNotInParallelConstraints()
    {
        if (_parallelConstraints is null)
        {
            return;
        }

        for (var i = _parallelConstraints.Count - 1; i >= 0; i--)
        {
            if (_parallelConstraints[i] is NotInParallelConstraint)
            {
                _parallelConstraints.RemoveAt(i);
            }
        }
    }
}

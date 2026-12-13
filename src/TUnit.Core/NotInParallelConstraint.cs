using TUnit.Core.Interfaces;

namespace TUnit.Core;

public record NotInParallelConstraint(IReadOnlyList<string> NotInParallelConstraintKeys) : IParallelConstraint
{
    internal const int DefaultOrder = int.MaxValue / 2;
    public int Order { get; set; } = DefaultOrder;
}

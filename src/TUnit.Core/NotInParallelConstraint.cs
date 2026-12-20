using TUnit.Core.Interfaces;

namespace TUnit.Core;

public record NotInParallelConstraint(IReadOnlyList<string> NotInParallelConstraintKeys) : IParallelConstraint
{
    internal const int DefaultOrder = int.MaxValue / 2;

    // Checked here, not only in NotInParallelAttribute: a constraint built directly would
    // otherwise carry a null key into the scheduler, which fails there instead of here.
    // Copied, so a caller that changes its array later cannot change the keys the scheduler
    // takes and releases.
    private readonly IReadOnlyList<string> _notInParallelConstraintKeys = Validate(NotInParallelConstraintKeys);

    public IReadOnlyList<string> NotInParallelConstraintKeys
    {
        get => _notInParallelConstraintKeys;
        init => _notInParallelConstraintKeys = Validate(value);
    }

    public int Order { get; set; } = DefaultOrder;

    private static IReadOnlyList<string> Validate(IReadOnlyList<string> keys)
    {
        if (keys is null)
        {
            throw new ArgumentNullException(nameof(NotInParallelConstraintKeys));
        }

        var copy = new string[keys.Count];
        for (var i = 0; i < copy.Length; i++)
        {
            copy[i] = keys[i] ?? throw new ArgumentException("No constraint key was provided", nameof(NotInParallelConstraintKeys));
        }

        return copy;
    }
}

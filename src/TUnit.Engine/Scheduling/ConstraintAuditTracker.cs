using System.Globalization;
using TUnit.Core;
using TUnit.Core.Logging;
using TUnit.Engine.Logging;

namespace TUnit.Engine.Scheduling;

/// <summary>
/// Implements <c>--audit-parallel-constraints</c>: strips [NotInParallel] and [ParallelLimiter]
/// constraints for an audit run and reports which constraints actually prevented failures
/// versus which appear to be load-only throttles (#7915).
/// </summary>
internal sealed class ConstraintAuditTracker
{
    private readonly Dictionary<string, List<AbstractExecutableTest>> _testsByConstraint = new(StringComparer.Ordinal);

    /// <summary>
    /// Strips [NotInParallel] and [ParallelLimiter] from every test in <paramref name="tests"/>
    /// while recording which constraints each test originally declared.
    /// </summary>
    public void StripConstraints(IReadOnlyList<AbstractExecutableTest> tests)
    {
        foreach (var test in tests)
        {
            if (test.Context.ParallelLimiter is { } limiter)
            {
                Record($"[ParallelLimiter] {limiter.GetType().Name}", test);
                test.Context.ParallelLimiter = null;
            }

            var constraints = test.Context.ParallelConstraints;
            if (constraints.Count == 0)
            {
                continue;
            }

            var hadNotInParallel = false;
            for (var i = 0; i < constraints.Count; i++)
            {
                if (constraints[i] is NotInParallelConstraint nip)
                {
                    hadNotInParallel = true;
                    if (nip.NotInParallelConstraintKeys.Count == 0)
                    {
                        Record("[NotInParallel]", test);
                    }
                    else
                    {
                        foreach (var key in nip.NotInParallelConstraintKeys)
                        {
                            Record($"[NotInParallel(\"{key}\")]", test);
                        }
                    }
                }
            }

            if (hadNotInParallel)
            {
                test.Context.RemoveNotInParallelConstraints();
            }
        }
    }

    private void Record(string constraintName, AbstractExecutableTest test)
    {
        if (!_testsByConstraint.TryGetValue(constraintName, out var list))
        {
            _testsByConstraint[constraintName] = list = [];
        }

        list.Add(test);
    }

    /// <summary>
    /// Formats the audit report lines comparing which stripped constraints saw test failures
    /// versus which passed completely unconstrained.
    /// </summary>
    internal string[] FormatReport(string? processName = null)
    {
        var source = string.IsNullOrEmpty(processName) ? string.Empty : $" ({processName})";
        if (_testsByConstraint.Count == 0)
        {
            return [$"Parallel constraint audit{source}: no [NotInParallel] or [ParallelLimiter] constraints found."];
        }

        var rows = new List<(string Constraint, int Total, int Failed)>(_testsByConstraint.Count);
        foreach (var entry in _testsByConstraint)
        {
            var failed = 0;
            foreach (var test in entry.Value)
            {
                if (test.Result?.State is TestState.Failed or TestState.Timeout || test.State == TestState.Failed)
                {
                    failed++;
                }
            }

            rows.Add((entry.Key, entry.Value.Count, failed));
        }

        rows.Sort(static (a, b) =>
        {
            var failedCompare = b.Failed.CompareTo(a.Failed);
            if (failedCompare != 0)
            {
                return failedCompare;
            }

            var totalCompare = b.Total.CompareTo(a.Total);
            return totalCompare != 0 ? totalCompare : string.CompareOrdinal(a.Constraint, b.Constraint);
        });

        var lines = new List<string>(rows.Count + 1)
        {
            FormattableString.Invariant($"Parallel constraint audit{source}: ran with {rows.Count} constraint(s) disabled.")
        };

        foreach (var (constraint, total, failed) in rows)
        {
            if (failed > 0)
            {
                lines.Add(FormattableString.Invariant($"  KEEP {constraint}: {failed} of {total} test(s) failed without this constraint."));
            }
            else
            {
                lines.Add(FormattableString.Invariant($"  CANDIDATE {constraint}: all {total} test(s) passed unconstrained (re-verify with repeated runs before removing)."));
            }
        }

        return lines.ToArray();
    }

    public void LogReport(ILogger logger)
    {
        foreach (var line in FormatReport(TestProcessName.Current))
        {
            logger.LogSessionMessage(line);
        }
    }
}

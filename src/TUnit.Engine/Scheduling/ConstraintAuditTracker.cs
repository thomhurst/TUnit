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
    private readonly Lock _lock = new();
    private readonly Dictionary<string, HashSet<AbstractExecutableTest>> _testsByConstraint = new(StringComparer.Ordinal);

    /// <summary>
    /// Strips [NotInParallel] and [ParallelLimiter] from every test in <paramref name="tests"/>
    /// while recording which constraints each test originally declared. Thread-safe for
    /// concurrent dynamic test batches.
    /// </summary>
    public void StripConstraints(IReadOnlyList<AbstractExecutableTest> tests)
    {
        lock (_lock)
        {
            foreach (var test in tests)
            {
                if (test.Context.ParallelLimiter is { } limiter)
                {
                    var limiterType = limiter.GetType();
                    Record($"[ParallelLimiter] {limiterType.FullName ?? limiterType.Name}", test);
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
    }

    private void Record(string constraintName, AbstractExecutableTest test)
    {
        if (!_testsByConstraint.TryGetValue(constraintName, out var tests))
        {
            _testsByConstraint[constraintName] = tests = [];
        }

        tests.Add(test);
    }

    /// <summary>
    /// Formats the audit report lines comparing which stripped constraints saw test failures,
    /// which had skipped/cancelled/unrun tests, and which passed completely unconstrained.
    /// </summary>
    internal string[] FormatReport(string? processName = null, bool runCancelled = false)
    {
        var source = string.IsNullOrEmpty(processName) ? string.Empty : $" ({processName})";
        List<(string Constraint, int Total, int Passed, int Failed, int Incomplete)> rows;

        lock (_lock)
        {
            if (_testsByConstraint.Count == 0)
            {
                return [$"Parallel constraint audit{source}: no [NotInParallel] or [ParallelLimiter] constraints found."];
            }

            rows = new List<(string Constraint, int Total, int Passed, int Failed, int Incomplete)>(_testsByConstraint.Count);
            foreach (var entry in _testsByConstraint)
            {
                var passed = 0;
                var failed = 0;
                var incomplete = 0;
                foreach (var test in entry.Value)
                {
                    var outcome = test.Result?.State ?? test.State;
                    if (outcome is TestState.Failed or TestState.Timeout)
                    {
                        failed++;
                    }
                    else if (outcome == TestState.Passed)
                    {
                        passed++;
                    }
                    else
                    {
                        incomplete++;
                    }
                }

                rows.Add((entry.Key, entry.Value.Count, passed, failed, incomplete));
            }
        }

        rows.Sort(static (a, b) =>
        {
            var failedCompare = b.Failed.CompareTo(a.Failed);
            if (failedCompare != 0)
            {
                return failedCompare;
            }

            var incompleteCompare = b.Incomplete.CompareTo(a.Incomplete);
            if (incompleteCompare != 0)
            {
                return incompleteCompare;
            }

            var totalCompare = b.Total.CompareTo(a.Total);
            return totalCompare != 0 ? totalCompare : string.CompareOrdinal(a.Constraint, b.Constraint);
        });

        var cancelledNote = runCancelled ? " (run was cancelled before completion)" : string.Empty;
        var lines = new List<string>(rows.Count + 1)
        {
            FormattableString.Invariant($"Parallel constraint audit{source}: ran with {rows.Count} constraint(s) disabled{cancelledNote}.")
        };

        foreach (var (constraint, total, passed, failed, incomplete) in rows)
        {
            if (failed > 0)
            {
                lines.Add(FormattableString.Invariant($"  KEEP {constraint}: {failed} of {total} test(s) failed without this constraint."));
            }
            else if (runCancelled || incomplete > 0 || passed == 0)
            {
                lines.Add(FormattableString.Invariant($"  INCOMPLETE {constraint}: {passed} passed, {incomplete} skipped/unrun of {total} test(s); cannot confirm safe to remove."));
            }
            else
            {
                lines.Add(FormattableString.Invariant($"  CANDIDATE {constraint}: all {total} test(s) passed unconstrained (re-verify with repeated runs before removing)."));
            }
        }

        return lines.ToArray();
    }

    public void LogReport(ILogger logger, bool runCancelled = false)
    {
        foreach (var line in FormatReport(TestProcessName.Current, runCancelled))
        {
            logger.LogSessionMessage(line);
        }
    }
}

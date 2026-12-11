using System.Diagnostics.CodeAnalysis;

namespace TUnit.Core.Settings;

/// <summary>
/// Controls concurrent test execution.
/// </summary>
public sealed class ParallelismSettings
{
    internal ParallelismSettings() { }

    /// <summary>
    /// Maximum number of tests to run in parallel. Default: <c>null</c> (= 2× CPU cores).
    /// Precedence: <c>--maximum-parallel-tests</c> → <c>TUNIT_MAX_PARALLEL_TESTS</c> → TUnitSettings → built-in default.
    /// </summary>
    public int? MaximumParallelTests
    {
        get => _maximumParallelTests;
        set
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value,
                    "MaximumParallelTests must be null, 0 (unlimited), or a positive number.");
            }

            _maximumParallelTests = value;
        }
    }

    private int? _maximumParallelTests;

    /// <summary>
    /// Whether TUnit changes the number of tests that run in parallel while the run is in progress.
    /// It raises the limit when the machine has CPU and memory to spare, lowers it when the CPUs
    /// are saturated, and keeps either change only if it completes more tests per second (or, for
    /// a lowering, no fewer). Memory pressure lowers the limit at once.
    /// <see cref="MaximumParallelTests"/>, when set, is where the limit starts and the highest it
    /// goes; otherwise it starts at 2× CPU cores and may reach 8×. <see cref="AdaptiveMinimumParallelTests"/>
    /// and <see cref="AdaptiveMaximumParallelTests"/> change the lowest and the highest. Default: <c>false</c>.
    /// Ready tests holding keys needed by other tests can take a session slot earlier, even when the bounds are equal.
    /// Enabled by any of <c>--adaptive-parallelism</c>, <c>TUNIT_ADAPTIVE_PARALLELISM</c> or TUnitSettings.
    /// This setting is experimental: its behavior may change, or it may be removed, in a future release.
    /// </summary>
    [Experimental("TUNITEXP001")]
    public bool Adaptive { get; set; }

    /// <summary>
    /// The lowest number of parallel tests adaptive parallelism goes to. Default: <c>null</c>
    /// (a quarter of the limit it starts at, with 2× CPU cores as the most that start counts for).
    /// Set it to 1 or 2 for tests that each use a lot of memory, so memory pressure can take the limit that low.
    /// Has no effect unless <see cref="Adaptive"/> is enabled.
    /// Precedence: <c>--adaptive-min-parallel-tests</c> → <c>TUNIT_ADAPTIVE_MIN_PARALLEL_TESTS</c> → TUnitSettings → built-in default.
    /// This setting is experimental: its behavior may change, or it may be removed, in a future release.
    /// </summary>
    [Experimental("TUNITEXP001")]
    public int? AdaptiveMinimumParallelTests
    {
        get => _adaptiveMinimumParallelTests;
        set => _adaptiveMinimumParallelTests = ValidateAdaptiveBound(value);
    }

    /// <summary>
    /// The highest number of parallel tests adaptive parallelism goes to. Default: <c>null</c>
    /// (<see cref="MaximumParallelTests"/> when set, otherwise 8× CPU cores).
    /// Set it above <see cref="MaximumParallelTests"/> to start at that limit and let the run go higher.
    /// Has no effect unless <see cref="Adaptive"/> is enabled.
    /// Precedence: <c>--adaptive-max-parallel-tests</c> → <c>TUNIT_ADAPTIVE_MAX_PARALLEL_TESTS</c> → TUnitSettings → built-in default.
    /// This setting is experimental: its behavior may change, or it may be removed, in a future release.
    /// </summary>
    [Experimental("TUNITEXP001")]
    public int? AdaptiveMaximumParallelTests
    {
        get => _adaptiveMaximumParallelTests;
        set => _adaptiveMaximumParallelTests = ValidateAdaptiveBound(value);
    }

    private int? _adaptiveMinimumParallelTests;
    private int? _adaptiveMaximumParallelTests;

    private static int? ValidateAdaptiveBound(int? value)
    {
        if (value < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value,
                "An adaptive parallelism bound must be null or a positive number.");
        }

        return value;
    }
}

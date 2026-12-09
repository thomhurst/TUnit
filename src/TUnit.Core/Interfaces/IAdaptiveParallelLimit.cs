using System.Diagnostics.CodeAnalysis;

namespace TUnit.Core.Interfaces;

/// <summary>
/// A parallel limit that TUnit adjusts while the tests run, between <see cref="MinimumLimit"/>
/// and <see cref="MaximumLimit"/>. Use it with <see cref="ParallelLimiterAttribute{TParallelLimit}"/>
/// when the right limit is a guess, for example for tests that share a database server.
/// </summary>
/// <remarks>
/// <para>
/// The run starts at <see cref="IParallelLimit.Limit"/>. While tests wait for this limit and
/// the machine has CPU and memory to spare, TUnit measures how many of the tests behind it
/// finish per second, raises the limit, measures again, and puts the limit back when the
/// raise did not help. When tests fail while a raise is being measured, and none failed in
/// the measurements before it, the raise is put back and the limit is not raised past that
/// point again in the run. Tests that were already failing before the raise do not count
/// against it.
/// </para>
/// <para>
/// The limit is lowered only while the CPUs are saturated and most of the running tests are
/// behind it. The lower limit is kept when throughput fell by no more than 7.5%. When too few
/// of its tests finish to compare throughput, the limit is not lowered. It is never lowered
/// for throughput alone. A limit that was raised above <see cref="IParallelLimit.Limit"/>
/// comes back down toward it for saturated CPUs whatever causes them.
/// </para>
/// <para>
/// A limiter that implements only <see cref="IParallelLimit"/> is never raised: under
/// adaptive parallelism its limit is a ceiling.
/// </para>
/// <para>
/// This needs .NET 8 or later. Elsewhere the limit stays at <see cref="IParallelLimit.Limit"/>.
/// This interface is experimental: its behavior may change, or it may be removed, in a future release.
/// </para>
/// </remarks>
[Experimental("TUNITEXP001")]
public interface IAdaptiveParallelLimit : IParallelLimit
{
    /// <summary>
    /// The lowest limit TUnit goes to. Values above <see cref="IParallelLimit.Limit"/> count as
    /// that limit, and values below 1 count as 1: at least one test always runs.
    /// </summary>
    int MinimumLimit { get; }

    /// <summary>
    /// The highest limit TUnit goes to. Values below <see cref="IParallelLimit.Limit"/> count as that limit.
    /// </summary>
    int MaximumLimit { get; }
}

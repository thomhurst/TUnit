#if NET
namespace TUnit.Engine.Scheduling;

/// <summary>Estimates the share of machine or container memory needed by one more test.</summary>
internal sealed class TestMemoryProjection
{
    private double? _previousUse;
    private int _previousSlots;
    private double _baselineUse;
    private int _baselineSlots;
    private int _samplesLeft;

    // What the wave had measured per test when one of its tests completed. Later growth adds to it.
    private double _measuredBeforeCompletion;
    private bool _testCompleted;
    private double _perTest;

    public int Observe(double? memoryUsed, int slots)
    {
        if (memoryUsed is not { } used)
        {
            // Never take a delta across a gap or against the runtime's GC pressure reading.
            _previousUse = null;
            _samplesLeft = 0;
            return int.MaxValue;
        }

        if (slots > _previousSlots && _previousUse is { } previous)
        {
            // A child process can take time to allocate after the test gets its slot.
            // Measure the whole wave of starts against the last reading before it began.
            if (_samplesLeft == 0 || _testCompleted)
            {
                _baselineUse = previous;
                _baselineSlots = _previousSlots;
                _measuredBeforeCompletion = 0;
                _testCompleted = false;
            }
            _samplesLeft = 8; // Two seconds at the controller's sampling interval.
        }
        else if (slots <= _baselineSlots)
        {
            // No more tests run than before the wave, so growth has no test to be charged to.
            _samplesLeft = 0;
        }
        else if (_samplesLeft > 0 && slots < _previousSlots && _previousUse is { } beforeCompletion)
        {
            // The tests that are left can still allocate, so keep watching. A completed test may leave
            // its memory behind: keep what was measured with it, and charge only new growth to the rest.
            _measuredBeforeCompletion += Math.Max(0, beforeCompletion - _baselineUse) / (_previousSlots - _baselineSlots);
            _baselineUse = beforeCompletion;
            _testCompleted = true;
        }

        if (_testCompleted)
        {
            // Memory released by the completed test must not hide what the others allocate next.
            _baselineUse = Math.Min(_baselineUse, used);
        }

        _previousSlots = slots;
        _previousUse = used;
        if (_samplesLeft > 0)
        {
            _samplesLeft--;
            var growth = _measuredBeforeCompletion + (used - _baselineUse) / (slots - _baselineSlots);
            if (growth > 0)
            {
                _perTest = growth;
            }
        }

        if (_perTest <= 0)
        {
            return int.MaxValue;
        }

        // Already running tests are included in used. Actual pressure has its own backoff.
        var room = Math.Max(0, AdaptiveParallelismController.HighMemoryUse - used);
        var additional = Math.Max(0, Math.Ceiling(room / _perTest) - 1);
        return slots + (int) Math.Min(int.MaxValue - slots, additional);
    }
}
#endif

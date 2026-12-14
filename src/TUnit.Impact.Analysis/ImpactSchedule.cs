namespace TUnit.ImpactAnalysis;

internal static class ImpactSchedule
{
    // Replay both schedules with identical host durations. Individual tests may overlap inside each host.
    internal static double EstimateSavings((double Milliseconds, bool Selected)[] hosts, int parallel)
    {
        var full = new double[parallel];
        var selected = new double[parallel];
        foreach (var host in hosts)
        {
            full[Array.IndexOf(full, full.Min())] += host.Milliseconds;
            if (host.Selected)
            {
                selected[Array.IndexOf(selected, selected.Min())] += host.Milliseconds;
            }
        }

        return Math.Max(0, full.Max() - selected.Max());
    }
}

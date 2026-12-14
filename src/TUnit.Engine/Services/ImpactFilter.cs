namespace TUnit.Engine.Services;

internal static class ImpactFilter
{
    // Unknown or missing links are not evidence that a test is safe to skip.
    internal static bool Include(Dictionary<string, List<string>>? properties, HashSet<string> inactive)
    {
        return properties == null ||
               !properties.TryGetValue("TUnit.Impact.Component", out var names) ||
               names.Count == 0 ||
               !names.TrueForAll(inactive.Contains);
    }
}

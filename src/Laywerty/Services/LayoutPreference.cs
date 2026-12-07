namespace Laywerty.Services;

internal static class LayoutPreference
{
    public static string? Resolve(IEnumerable<string> candidates, IEnumerable<string> preferences)
    {
        var ids = candidates.ToArray();
        if (ids.Length == 1)
            return ids[0];

        var selected = preferences.Where(ids.Contains).Take(2).ToArray();
        return selected.Length == 1 ? selected[0] : null;
    }
}

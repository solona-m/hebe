namespace Hebe.Updates;

public sealed record SettingWrite(string Group, IReadOnlyList<string> Options);

/// <summary>
/// Carries one collection's choices to the new version by group and option NAME. Penumbra keeps them by group name but
/// by option position, so a moved option would otherwise become its neighbour. Options new to a group the player had stay
/// off; a new group, and a group where nothing the player chose is left, gets the pack's default.
/// </summary>
public static class SettingsCarry
{
    /// <returns>Only what differs from <paramref name="now"/>.</returns>
    public static List<SettingWrite> Plan(IReadOnlyDictionary<string, List<string>> before, IReadOnlyList<ModGroup> groups, IReadOnlyDictionary<string, List<string>> now)
    {
        var writes = new List<SettingWrite>();
        foreach (var g in groups)
        {
            if (g.Options.Count == 0) continue;
            IReadOnlyList<string> wanted = g.Defaults;
            if (before.TryGetValue(g.Name, out var chosen))
            {
                var kept = g.Options.Where(chosen.Contains).ToList();
                if (kept.Count > 0 || (chosen.Count == 0 && !g.IsSingle)) wanted = g.IsSingle ? kept.Take(1).ToList() : kept;
            }
            if (now.TryGetValue(g.Name, out var current) ? wanted.ToHashSet().SetEquals(current) : wanted.Count == 0) continue;
            writes.Add(new SettingWrite(g.Name, wanted));
        }
        return writes;
    }
}

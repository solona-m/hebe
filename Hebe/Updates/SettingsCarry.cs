namespace Hebe.Updates;

public sealed record SettingWrite(string Group, IReadOnlyList<string> Options);

/// <summary>A choice the new version has no place for. A null option: nothing was ticked, and the group now always has one chosen.</summary>
public sealed record LostChoice(string Group, string? Option);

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
            var wanted = (before.TryGetValue(g.Name, out var chosen) ? Kept(chosen, g) : null) ?? g.Defaults;
            if (now.TryGetValue(g.Name, out var current) ? wanted.ToHashSet().SetEquals(current) : wanted.Count == 0) continue;
            writes.Add(new SettingWrite(g.Name, wanted));
        }
        return writes;
    }

    /// <summary>What <see cref="Plan"/> would not carry over.</summary>
    public static List<LostChoice> Lost(IReadOnlyDictionary<string, List<string>> before, IReadOnlyList<ModGroup> groups)
    {
        var lost = new List<LostChoice>();
        foreach (var (name, chosen) in before)
        {
            var g = groups.FirstOrDefault(g => g.Name == name && g.Options.Count > 0);
            var kept = g == null ? null : Kept(chosen, g);
            if (chosen.Count == 0 && g != null && kept == null) lost.Add(new LostChoice(name, null));
            lost.AddRange(chosen.Where(o => kept?.Contains(o) != true).Select(o => new LostChoice(name, o)));
        }
        return lost;
    }

    /// <summary>What is left of a choice in the new version's group; null when nothing is, and the default applies.</summary>
    private static IReadOnlyList<string>? Kept(List<string> chosen, ModGroup g)
    {
        var kept = g.Options.Where(chosen.Contains).ToList();
        if (kept.Count == 0 && (chosen.Count > 0 || g.IsSingle)) return null;
        return g.IsSingle ? kept.Take(1).ToList() : kept;
    }
}

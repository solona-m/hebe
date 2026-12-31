using Hebe.Sources;
using Hebe.Updates;

namespace Hebe.Gui;

/// <summary>Everything Hebe draws on one mod's page. Made on the game thread, read by the drawing code, never changed.</summary>
public sealed record ModView(string Folder, string Name, string Text)
{
    public bool CanUpdate { get; init; }
    public bool CanReinstall { get; init; }
    /// <summary>A copy from Heliosphere that solona.art can take over, and the choices that would be lost, by exact name.</summary>
    public bool CanMove { get; init; }
    public IReadOnlyList<LostChoice> Missing { get; init; } = [];
    public bool AsksAuthor { get; init; }
    public bool CanAskAgain { get; init; }
    public IReadOnlyList<Offer> Suggestions { get; init; } = [];
    public string? Page { get; init; }
    /// <summary>Whether the page offers a choice for this mod, and what it is now.</summary>
    public bool HasChoice { get; init; }
    public UpdateMode? Choice { get; init; }
    /// <summary>There is an update to install, and the player hasn't said never: the picture says so.</summary>
    public bool UpdateWaiting { get; init; }
    public bool NeedsAnswer => AsksAuthor || Suggestions.Count > 0;
}

public sealed record SettingsView(string SourceName, UpdateMode Mode, string Status, bool CanCheck, IReadOnlyList<(string Folder, string Name)> Questions)
{
    public bool ShowPictures { get; init; }
    public static readonly SettingsView Empty = new("", UpdateMode.Automatic, "", false, []);
}

/// <summary>What the player is told outside Penumbra. No windows: one notification each.</summary>
public interface INotices
{
    void Updated(IReadOnlyList<(string Folder, string Name)> mods);
    void Moved(IReadOnlyList<(string Folder, string Name)> mods);
    void Available(IReadOnlyList<(string Folder, string Name)> mods);
    void Problem(string text, string? folder);
}

public static class NoticeText
{
    public static string MovedTitle(int count) => count == 1 ? "Mod now updates from solona.art" : $"{count} mods now update from solona.art";
    public static string Moved(IReadOnlyList<(string Folder, string Name)> mods) =>
        Names(mods) + (mods.Count == 1 ? "\nIt" : "\nThey") + " came from Heliosphere. You'll see it after a redraw or a zone change.";

    /// <summary>Up to five names, then how many more.</summary>
    public static string Names(IReadOnlyList<(string Folder, string Name)> mods) =>
        string.Join("\n", mods.Take(5).Select(m => m.Name)) + (mods.Count > 5 ? $"\nand {mods.Count - 5} more" : "");
}

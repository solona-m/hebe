namespace Hebe.Penumbra;

/// <summary>One collection's own settings for a mod.</summary>
public sealed record ModSettings(bool Enabled, int Priority, Dictionary<string, List<string>> Options);

/// <summary>
/// What Hebe asks of Penumbra. Folder names are Penumbra's exact ones: it stores settings under them, capitals
/// included. Every call may throw, and "true" from <see cref="Reload"/> and <see cref="Add"/> only means they returned:
/// Penumbra reports success for a mod it couldn't load, so read <see cref="Mods"/> afterwards. Game thread only,
/// except <see cref="Supports"/>, which only looks names up in a fixed set.
/// </summary>
public interface IPenumbra
{
    /// <summary>Penumbra runs and is new enough.</summary>
    bool Usable { get; }
    string? ModRoot();
    /// <summary>Folder name to mod name.</summary>
    IReadOnlyDictionary<string, string> Mods();
    /// <summary>With the folder missing, Penumbra drops the mod and keeps its settings by group name.</summary>
    void Reload(string folder);
    void Add(string folder);
    /// <summary>The mod's place in Penumbra's list: folders and shown name, separated by "/".</summary>
    string ListPlace(string folder);
    /// <summary>False when refused, as for a taken name.</summary>
    bool SetListPlace(string folder, string path);
    IReadOnlyList<Guid> Collections();
    /// <summary>Null when the collection has no settings of its own for the mod (it inherits, or never chose).</summary>
    ModSettings? OwnSettings(Guid collection, string folder);
    void Inherit(Guid collection, string folder);
    void SetEnabled(Guid collection, string folder, bool enabled);
    void SetPriority(Guid collection, string folder, int priority);
    void SetOptions(Guid collection, string folder, string group, IReadOnlyList<string> options);
    bool HasTemporarySettings(string folder);
    bool Supports(IReadOnlyList<string> features);
}

namespace Hebe.Core;

/// <summary>A site Hebe can update mods from: one class, registered in Plugin.cs (docs/adr/0005).</summary>
public interface IUpdateSource : IDisposable
{
    /// <summary>Its name in the settings, see <see cref="SourceId"/>.</summary>
    string Id { get; }
    string DisplayName { get; }
    /// <summary>What happens until the player chooses otherwise. A new site only notifies.</summary>
    UpdateMode DefaultMode => UpdateMode.NotifyOnly;
    /// <summary>A list has been read and can be used. Without one, <see cref="Match"/> finds nothing.</summary>
    bool HasList { get; }
    /// <summary>The link is this site's, whether or not the mod is on its list.</summary>
    bool Recognises(string? website);
    /// <summary>Reads the list again. A failure throws and leaves the last good list in use.</summary>
    Task Refresh(CancellationToken ct);
    /// <summary>Found by the mod's link or the key the player confirmed; otherwise at most suggested. Never given a copy from Heliosphere.</summary>
    MatchResult Match(InstalledMod mod, string? confirmedKey);
    /// <summary>Leaves the checked pack in <paramref name="file"/>, or throws and leaves nothing.</summary>
    Task Download(Offer offer, string file, IProgress<double>? progress, CancellationToken ct);
    Task<byte[]> FetchPicture(Picture picture, CancellationToken ct);
}

/// <summary>Optional: the site takes over its author's own mods from Heliosphere (docs/adr/0004).</summary>
public interface IHeliosphereMoves
{
    /// <summary>The author's account, as Heliosphere's marker files have it.</summary>
    string HeliosphereAuthorId { get; }
    /// <summary>Only when it is certainly the same mod: nothing is asked.</summary>
    Offer? MatchCopy(InstalledMod copy);
}

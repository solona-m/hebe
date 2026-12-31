using Hebe.Updates;

namespace Hebe.Sources;

public enum UpdateMode
{
    Automatic,
    NotifyOnly,
    /// <summary>For one mod only, never for a whole source.</summary>
    Never,
}

/// <summary>The current pack of one mod. <see cref="Key"/> names it in the config; for a hidden mod it is the ID, never its address.</summary>
public sealed record Offer(string Key, string DownloadSlug, string DisplayName, string Author, string Version, long Size, string Sha256, bool Auto, string? Page)
{
    /// <summary>Its picture on the site; a hidden mod never has one.</summary>
    public Picture? Picture { get; init; }
    /// <summary>A copy of it from Heliosphere moves only when the player asks: the site's stop switch.</summary>
    public bool AskBeforeMove { get; init; }
}

public abstract record MatchResult
{
    public sealed record Found(Offer Offer) : MatchResult;
    public sealed record Suggest(IReadOnlyList<Offer> Offers) : MatchResult;
    public sealed record None : MatchResult;
}

/// <summary>A site Hebe can update mods from. solona.art is the only one today.</summary>
public interface IUpdateSource
{
    /// <summary>The key of the player's setting for this source.</summary>
    string Id { get; }
    string DisplayName { get; }
    /// <summary>What happens until the player chooses otherwise.</summary>
    UpdateMode DefaultMode { get; }
    /// <summary>Reads the list again. A failure throws and leaves the last good list in use.</summary>
    Task Refresh(CancellationToken ct);
    MatchResult Match(InstalledMod mod, string? confirmedKey);
    /// <summary>Leaves the checked pack in <paramref name="file"/>, or throws and leaves nothing.</summary>
    Task Download(Offer offer, string file, IProgress<double>? progress, CancellationToken ct);
}

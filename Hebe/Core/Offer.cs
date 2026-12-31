namespace Hebe.Core;

public enum UpdateMode
{
    Automatic,
    NotifyOnly,
    /// <summary>For one mod only, never for a whole source.</summary>
    Never,
}

/// <summary>
/// The current pack of one mod. <see cref="Key"/> names it in the settings and starts with "&lt;source&gt;/", except the first site's.
/// For a hidden mod it is the ID, never its address.
/// </summary>
public sealed record Offer(string Source, string Key, string DownloadSlug, string DisplayName, string Author, string Version, long Size, string Sha256, bool Auto, string? Page)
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

/// <summary>A choice the new version has no place for. A null option: nothing was ticked, and the group now always has one chosen.</summary>
public sealed record LostChoice(string Group, string? Option);

namespace Hebe.Core;

public enum UpdateMode
{
    Automatic,
    NotifyOnly,
    /// <summary>For one mod only, never for a whole source.</summary>
    Never,
}

/// <summary>The current pack of one mod. <see cref="Key"/> names it in the settings: "&lt;source&gt;/…", except the first site's. A hidden mod's is its ID, never its address.</summary>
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

/// <summary>A choice the new version has no place for. Null option: nothing was ticked, and one must be now.</summary>
public sealed record LostChoice(string Group, string? Option);

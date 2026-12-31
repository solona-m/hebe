using Hebe.Sources;

namespace Hebe.Updates;

/// <summary>When a mod is updated: the feed contract's rules 3 and 7.</summary>
public static class UpdateRules
{
    /// <param name="baselineSha">The feed's hash when the mod was first seen or last installed; null on first sight.</param>
    /// <param name="installedSha">The pack Hebe itself installed last. Its own version text may be lower than the feed's, so the hash decides.</param>
    public static bool IsNewer(string installedVersion, Offer offer, string? baselineSha, string? installedSha)
    {
        if (installedSha == offer.Sha256) return false;
        bool changed = baselineSha != null && baselineSha != offer.Sha256;
        return VersionText.Compare(offer.Version, installedVersion) switch
        {
            > 0 => true,
            < 0 => false,
            _ => changed,   // the same, or one side can't be read
        };
    }

    /// <summary>
    /// Whether a copy from Heliosphere may be replaced: never by something older. Both versions it states count, since
    /// the marker's and meta.json's can differ. A version that can't be read is no permission.
    /// </summary>
    public static bool CanMove(InstalledMod mod, Offer offer) =>
        mod.Heliosphere is { } copy && VersionText.Compare(offer.Version, copy.Version) >= 0 && VersionText.Compare(offer.Version, mod.Version) >= 0;

    /// <summary>The copy names someone else: it may be another person's version of the mod. A hidden entry has no author to compare.</summary>
    public static bool AsksAuthor(string installedAuthor, Offer offer)
    {
        var mine = FeedText.Clean(installedAuthor);
        return mine.Length > 0 && offer.Author.Length > 0 && !string.Equals(mine, offer.Author, StringComparison.OrdinalIgnoreCase);
    }

    public static UpdateMode Effective(UpdateMode? mod, UpdateMode? source, UpdateMode sourceDefault) => mod ?? source ?? sourceDefault;
}

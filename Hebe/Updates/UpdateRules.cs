using Hebe.Core;
using Hebe.Settings;

namespace Hebe.Updates;

/// <summary>When a mod is updated: the feed contract's rules 3 and 7.</summary>
public static class UpdateRules
{
    /// <summary>A pack that failed is tried once a day.</summary>
    private static readonly TimeSpan TryAgain = TimeSpan.FromHours(24);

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

    /// <summary>A copy's choice is kept by its ID; one made before Heliosphere took the folder over still counts until then.</summary>
    public static UpdateMode? ChoiceOf(ModRecord? record, HeliosphereRecord? copy) => copy?.Choice ?? record?.Choice;

    public static Decision Decide(RuleInput input)
    {
        var (mod, match, record, copyRecord, _, queued, now) = input;
        var copy = mod.Heliosphere;
        bool found = match is MatchResult.Found;
        IReadOnlyList<Offer> offers = match switch { MatchResult.Found f => [f.Offer], MatchResult.Suggest s => s.Offers, _ => [] };
        var offer = offers is [var only] ? only : null;
        string? source = offers.Select(o => o.Source).Distinct().ToList() is [var one] ? one : null;
        // what was remembered for another site says nothing about this offer
        var about = offer != null && record?.IsAbout(offer.Source) == true ? record : null;

        bool refused = record?.Refused == true && !(found && about == null);
        bool accepted = offer != null && (!AsksAuthor(mod.Author, offer) || about?.AuthorAccepted == true);
        bool newer = offers.Any(o => copy != null ? CanMove(mod, o) : IsNewer(mod.Version, o, Baseline(record, o), record?.InstalledSha));
        bool usableMove = copy != null && found && offer!.Auto && newer;
        var choice = ChoiceOf(record, copy == null ? null : copyRecord);
        var mode = choice ?? (source != null && input.SourceModes.TryGetValue(source, out var m) ? m : UpdateMode.NotifyOnly);

        var verdict = offers.Count == 0 ? Verdict.NotOurs
            : refused ? Verdict.LeftAlone
            : copy != null ? mode == UpdateMode.Never ? Verdict.StaysWithHeliosphere : usableMove ? Verdict.MayMove : Verdict.HeliosphereAhead
            : !found ? Verdict.AskWhich
            : !offer!.Auto ? Verdict.CannotUpdate
            : !accepted ? Verdict.AskAuthor
            : newer ? Verdict.Newer : Verdict.UpToDate;

        return new Decision(verdict)
        {
            Source = source, Offer = offer, Suggestions = found ? [] : offers, Choice = choice, Mode = mode, IsNewer = newer, Queued = queued,
            TriedToday = found && about?.TriedSha == offer!.Sha256 && about.TriedAt is { } at && now >= at && now - at < TryAgain,
            Held = copy != null && offer != null && copyRecord != null && copyRecord.Held.TryGetValue(copy.MarkerSha, out var held) && held.Pack == offer.Sha256 ? held : null,
            MovedBefore = copy != null && copyRecord?.Moved == true,
            Picture = refused || copy != null ? null : found ? accepted ? offer!.Picture : null
                // a wrong picture harms nothing, so it doesn't wait for the answer; a named author was already compared
                : FeedText.Clean(mod.Author).Length > 0 ? offer?.Picture : null,
            Drop = copy == null || refused ? JobDrop.Nothing : !usableMove ? JobDrop.All : offer!.AskBeforeMove || mode != UpdateMode.Automatic ? JobDrop.Unasked : JobDrop.Nothing,
            Remember = copy == null && !refused && offer is { Auto: true } && Baseline(record, offer) == null && (found || record?.Source == null || about != null),
        };
    }

    /// <summary>A hash remembered for another mod or site says nothing about this one. Older records don't name the mod.</summary>
    private static string? Baseline(ModRecord? r, Offer offer) => r != null && r.IsAbout(offer.Source) && (r.BaselineKey == null || r.BaselineKey == offer.Key) ? r.BaselineSha : null;
}

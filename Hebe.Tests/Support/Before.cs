using System.Text.RegularExpressions;
using Hebe.Core;
using Hebe.Settings;
using Hebe.Updates;
using Old = Hebe.Tests.Before;

namespace Hebe.Tests.Support;

/// <summary>Puts today's types and the frozen ones of 2612.32 side by side.</summary>
internal static class Same
{
    private static string Show(bool update, bool reinstall, bool move, bool author, bool again, bool choice, bool waiting, string text, string missing, string suggestions, string? page, string? chosen) =>
        (Regex.IsMatch(text, "^Hebe: (waiting|downloading)") ? "JOB" : text) + $" |{(update ? " update" : "")}{(reinstall ? " reinstall" : "")}{(move ? " move" : "")}{(author ? " author" : "")}"
        + $"{(again ? " again" : "")}{(choice ? " choice " + chosen : "")}{(waiting ? " tag" : "")} | {missing} | {suggestions} | {page}";

    public static string Show(Old.ModView? v) => v == null ? "nothing" : Show(v.CanUpdate, v.CanReinstall, v.CanMove, v.AsksAuthor, v.CanAskAgain, v.HasChoice, v.UpdateWaiting, v.Text,
        string.Join(",", v.Missing.Select(m => m.Group + ":" + m.Option)), string.Join(",", v.Suggestions.Select(o => $"{o.Key} {o.DisplayName} {o.Version}")), v.Page, v.Choice?.ToString());

    public static string Show(ModView? v) => v == null ? "nothing" : Show(v.CanUpdate, v.CanReinstall, v.CanMove, v.AsksAuthor, v.CanAskAgain, v.HasChoice, v.UpdateWaiting, v.Text,
        string.Join(",", v.Missing.Select(m => m.Group + ":" + m.Option)), string.Join(",", v.Suggestions.Select(o => $"{o.Offer.Key} {o.Text}")), v.Page, v.Choice?.ToString());

    public static UpdateMode? Today(Old.UpdateMode? m) => (UpdateMode?)(int?)m;

    public static ModRecord? Today(Old.ModRecord? r) => r == null ? null : new ModRecord
    {
        Source = "solona.art", Choice = Today(r.Choice), BaselineSha = r.BaselineSha, BaselineKey = r.BaselineKey, InstalledSha = r.InstalledSha, AuthorAccepted = r.AuthorAccepted,
        ConfirmedKey = r.ConfirmedKey, Refused = r.Refused, TriedSha = r.TriedSha, TriedAt = r.TriedAt,
    };

    public static HeliosphereRecord? Today(Old.HeliosphereRecord? r) => r == null ? null : new HeliosphereRecord
    {
        Moved = r.Moved, Choice = Today(r.Choice), Held = r.Held.ToDictionary(h => h.Key, h => new HeldMove { Pack = h.Value.Pack, Missing = h.Value.Missing.Select(m => new LostChoice(m.Group, m.Option)).ToList() }),
    };

    /// <summary>Null when the decision has the effects it should have next to the old rule, otherwise what differs.</summary>
    /// <param name="queued">Null, or an update that is waiting: asked for by the player, or not.</param>
    public static string? Differs(Decision d, InstalledMod mod, Old.Feed feed, Func<Old.Configuration> config, Old.InstalledMod was, (bool Asked, bool Swapping)? queued, DateTime now)
    {
        Old.Rule Rule(Old.Configuration c)
        {
            List<Old.Job> jobs = [];
            if (queued is var (asked, swapping) && feed.Match(was, c.Mods.GetValueOrDefault(was.Folder)?.ConfirmedKey) is Old.MatchResult.Found f)
                jobs.Add(new Old.Job(was, f.Offer, asked) { Stage = swapping ? Old.Stage.Swapping : Old.Stage.Queued });
            return new Old.Rule(feed, c, [was], jobs, now);
        }
        string Outcome(string? hash, string? key, bool job, bool news, bool? starts, string view, string? picture) => $"hash {hash} of {key}; job {job}; news {news}; button {starts}; {view}; picture {picture}";

        var before = config();
        var facts = Rule(before).Facts(was, queued == null ? null : new Old.JobProgress("waiting for its turn", false, false));
        string? oldPicture = Old.ModViews.PictureOf(was, facts.Match, facts.Record)?.Src;
        var decided = Rule(before);
        bool had = decided.jobs.Count > 0;
        decided.Decide();
        bool? pressed = null;
        if (!had) { var press = Rule(config()); press.Press(was.Folder); pressed = press.jobs.Count > 0; }
        var r = before.Mods.GetValueOrDefault(was.Folder);
        // different on purpose (ADR 0005): 2612.32 still installed a waiting update after the site stopped it
        bool stopped = d.Verdict == Verdict.CannotUpdate && had && !queued!.Value.Swapping;
        string old = Outcome(r?.BaselineSha, r?.BaselineKey, decided.jobs.Count > 0 && !stopped, decided.notices.News.Count > 0, pressed, Show(Old.ModViews.Of(facts, "solona.art")), oldPicture);

        var record = config().Mods.GetValueOrDefault(was.Folder);
        var (hash, hashOf) = d.Remember ? (d.Offer!.Sha256, d.Offer.Key) : (record?.BaselineSha, record?.BaselineKey);
        bool stays = had && (queued!.Value.Swapping || d.Drop == JobDrop.Nothing || (d.Drop == JobDrop.Unasked && queued.Value.Asked));
        string today = Outcome(hash, hashOf, stays || d.StartsByItself, d.Announces, had ? null : d.MayStart,
                               Show(ModViews.Of(mod, d, null, queued == null ? null : new JobProgress("waiting for its turn", false, false), s => s)), d.Picture?.Address.Replace("https://solona.art/", ""));
        return old == today ? null : $"{mod.Folder} ({mod.Name} {mod.Version} by {mod.Author}):\n  old {old}\n  new {today}";
    }
}

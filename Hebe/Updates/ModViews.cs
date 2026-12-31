using Hebe.Core;
using Hebe.Settings;

namespace Hebe.Updates;

/// <param name="HeldUp">It has been held up for a while and the player was told; the text says by what.</param>
public sealed record JobProgress(string Text, bool CanSkipTheWait, bool HeldUp);

/// <summary>Turns a decision into the words and buttons on a mod's page.</summary>
public static class ModViews
{
    /// <summary>Null for a mod Hebe has nothing to say about.</summary>
    /// <param name="nameOf">A site's name, by its ID.</param>
    public static ModView? Of(InstalledMod mod, Decision d, UpdateProblem? problem, JobProgress? job, Func<string, string> nameOf)
    {
        string site = d.Source == null ? "" : nameOf(d.Source);
        string name = Short(mod.Name);
        ModView View(string text) => new(mod.Folder, name, text) { Source = d.Source ?? "", SourceName = site };
        switch (d.Verdict)
        {
            case Verdict.LeftAlone: return View("Hebe leaves this copy alone, as you asked.") with { CanAskAgain = true };
            case Verdict.StaysWithHeliosphere: return View("Heliosphere keeps this mod up to date, as you chose.") with { HasChoice = true, Choice = d.Choice };
            case Verdict.CannotUpdate: return View("Hebe can't update this mod by itself.") with { Page = d.Offer!.Page };
            // a question is only worth asking when the answer would change something
            case Verdict.AskWhich when d.IsNewer:
                return View(d.Offer is { } only ? $"Is this {Shown(only, mod)} from {site}?" : site.Length > 0 ? $"Is this one of these mods from {site}?" : "Is this one of these mods?") with
                {
                    Suggestions = d.Suggestions.Select(o => new Suggestion(o, $"{o.DisplayName} {o.Version}" + (site.Length > 0 ? "" : $" ({nameOf(o.Source)})"))).ToList(),
                };
            case Verdict.AskAuthor when d.IsNewer:
                return View($"This copy says it is by {Short(mod.Author)}, not {d.Offer!.Author}. Update it from {site}?") with { AsksAuthor = true };
            case Verdict.Newer or Verdict.UpToDate or Verdict.MayMove: break;
            default: return null;
        }

        var offer = d.Offer!;
        bool move = d.Verdict == Verdict.MayMove;
        var view = View("") with { HasChoice = true, Choice = d.Choice, UpdateWaiting = d.Verdict == Verdict.Newer && d.Choice != UpdateMode.Never };
        ModView Start(string text, bool can) => move ? view with { Text = text, CanMove = can } : view with { Text = text, CanUpdate = can };
        if (job != null) return Start(job.HeldUp ? job.Text : "Hebe: " + job.Text, job.CanSkipTheWait && !job.HeldUp);
        if (problem is { } p) return Start($"Hebe: the update didn't work: {UpdateProblems.Text(p, site)}.", d.MayStart) with { Page = offer.Page };
        if (d.TriedToday) return Start("Hebe: the update didn't work today. Hebe tries again tomorrow.", false) with { Page = offer.Page };
        if (move)
            return d.Held switch
            {
                { Missing.Count: 0 } => Start($"Hebe: the move to {site} didn't work.", true),
                { Missing: var missing } => Start($"This mod is also on {site}, but that version doesn't have options you use: {string.Join("; ", missing.Select(Lost))}. Hebe leaves it with Heliosphere unless you move it.", true)
                    with { Missing = missing.ToList() },
                null when d.MovedBefore => Start($"Hebe has moved this mod to {site} before, so it leaves this copy with Heliosphere.", true),
                null => Start($"This mod is also on {site}. Hebe can keep it up to date from there instead of Heliosphere.", true),
            };
        if (d.IsNewer) return Start(VersionText.Compare(offer.Version, mod.Version) > 0 ? $"Hebe: {offer.Version} is available" : "Hebe: a new version is available", true);
        string version = Short(mod.Version);
        return view with { Text = version.Length > 0 ? $"Hebe: up to date ({version})" : "Hebe: up to date", CanReinstall = true };
    }

    private static string Lost(LostChoice l) => $"{Short(l.Group)}: {(l.Option == null ? "nothing chosen" : Short(l.Option))}";

    public static string NameOf(IReadOnlyDictionary<string, InstalledMod> mods, string folder) => Short(mods.TryGetValue(folder, out var m) ? m.Name : folder);
    public static string Shown(Offer offer, InstalledMod mod) => Short(offer.DisplayName.Length > 0 ? offer.DisplayName : mod.Name);

    /// <summary>Names come from mod files, so they are cleaned and cut before they are shown.</summary>
    public static string Short(string text)
    {
        text = FeedText.Clean(text);
        return FeedText.Length(text) <= 100 ? text : string.Concat(text.EnumerateRunes().Take(99)) + "…";
    }
}

using Hebe.Core;
using Hebe.Settings;

namespace Hebe.Updates;

/// <param name="HeldUp">It has been held up for a while and the player was told; the text says by what.</param>
public sealed record JobProgress(string Text, bool CanSkipTheWait, bool HeldUp);

/// <summary>What is known about one mod when its view is made.</summary>
public sealed record ModFacts(InstalledMod Mod, MatchResult Match, ModRecord? Record, bool IsNewer, bool TriedToday, UpdateProblem? Problem, JobProgress? Job)
{
    /// <summary>For a copy from Heliosphere: what is remembered by its ID, the choice in effect, and a move that didn't go through.</summary>
    public HeliosphereRecord? Copy { get; init; }
    public UpdateMode? Choice { get; init; }
    public UpdateMode Mode { get; init; }
    public HeldMove? Held { get; init; }
}

/// <summary>Turns what Hebe knows into the words and buttons on a mod's page.</summary>
public static class ModViews
{
    /// <summary>Null for a mod Hebe has nothing to say about.</summary>
    public static ModView? Of(ModFacts f, string source)
    {
        var (mod, record) = (f.Mod, f.Record);
        string name = Short(mod.Name);
        if (f.Match is MatchResult.None) return null;
        if (record?.Refused == true) return new ModView(mod.Folder, name, "Hebe leaves this copy alone, as you asked.") { CanAskAgain = true };
        if (mod.Heliosphere != null) return OfCopy(f, ((MatchResult.Found)f.Match).Offer, name);
        // a question is only worth asking when the answer would change something
        if (f.Match is MatchResult.Suggest { Offers: var offers })
            return !f.IsNewer ? null : new ModView(mod.Folder, name, offers.Count == 1 ? $"Is this {Shown(offers[0], mod)} from {source}?" : $"Is this one of these mods from {source}?") { Suggestions = offers };
        var offer = ((MatchResult.Found)f.Match).Offer;
        if (!offer.Auto) return new ModView(mod.Folder, name, "Hebe can't update this mod by itself.") { Page = offer.Page };
        if (UpdateRules.AsksAuthor(mod.Author, offer) && record?.AuthorAccepted != true)
            return !f.IsNewer ? null : new ModView(mod.Folder, name, $"This copy says it is by {Short(mod.Author)}, not {offer.Author}. Update it from {source}?") { AsksAuthor = true };

        var view = new ModView(mod.Folder, name, "") { HasChoice = true, Choice = record?.Choice, UpdateWaiting = f.IsNewer && record?.Choice != UpdateMode.Never };
        if (f.Job is { } job)
            return job.HeldUp ? view with { Text = job.Text }
                              : view with { Text = "Hebe: " + job.Text, CanUpdate = job.CanSkipTheWait };
        if (f.Problem is { } p) return view with { Text = $"Hebe: the update didn't work: {UpdateProblems.Text(p)}.", CanUpdate = !f.TriedToday, Page = offer.Page };
        if (f.TriedToday) return view with { Text = "Hebe: the update didn't work today. Hebe tries again tomorrow.", Page = offer.Page };
        if (f.IsNewer)
            return view with { Text = VersionText.Compare(offer.Version, mod.Version) > 0 ? $"Hebe: {offer.Version} is available" : "Hebe: a new version is available", CanUpdate = true };
        string version = Short(mod.Version);
        return view with { Text = version.Length > 0 ? $"Hebe: up to date ({version})" : "Hebe: up to date", CanReinstall = true };
    }

    /// <summary>One of Solona's mods that Heliosphere still keeps. Newer here means the site's version may take its place.</summary>
    private static ModView? OfCopy(ModFacts f, Offer offer, string name)
    {
        var view = new ModView(f.Mod.Folder, name, "Heliosphere keeps this mod up to date, as you chose.") { HasChoice = true, Choice = f.Choice };
        if (f.Mode == UpdateMode.Never) return view;
        if (!f.IsNewer) return null;
        if (f.Job is { } job) return view with { Text = job.HeldUp ? job.Text : "Hebe: " + job.Text, CanMove = job.CanSkipTheWait && !job.HeldUp };
        if (f.Problem is { } p) return view with { Text = $"Hebe: the update didn't work: {UpdateProblems.Text(p)}.", CanMove = !f.TriedToday, Page = offer.Page };
        if (f.TriedToday) return view with { Text = "Hebe: the update didn't work today. Hebe tries again tomorrow.", Page = offer.Page };
        if (f.Held is { Missing.Count: 0 }) return view with { Text = "Hebe: the move to solona.art didn't work.", CanMove = true };
        if (f.Held is { Missing: var missing })
            return view with
            {
                Text = $"This mod is also on solona.art, but that version doesn't have options you use: {string.Join("; ", missing.Select(Lost))}. Hebe leaves it with Heliosphere unless you move it.",
                CanMove = true, Missing = missing.ToList(),
            };
        return view with
        {
            Text = f.Copy?.Moved == true ? "Hebe has moved this mod to solona.art before, so it leaves this copy with Heliosphere."
                                         : "This mod is also on solona.art. Hebe can keep it up to date from there instead of Heliosphere.",
            CanMove = true,
        };
    }

    private static string Lost(LostChoice l) => $"{Short(l.Group)}: {(l.Option == null ? "nothing chosen" : Short(l.Option))}";

    /// <summary>
    /// The picture for a mod's page. A wrong picture harms nothing, so unlike an update it doesn't wait for the player to say
    /// the mod is the site's: the same name and author as exactly one of the site's mods is enough.
    /// </summary>
    public static Picture? PictureOf(InstalledMod mod, MatchResult match, ModRecord? record) => record?.Refused == true || mod.Heliosphere != null ? null : match switch
    {
        MatchResult.Found { Offer: var o } when !UpdateRules.AsksAuthor(mod.Author, o) || record?.AuthorAccepted == true => o.Picture,
        MatchResult.Suggest { Offers: [var only] } when FeedText.Clean(mod.Author).Length > 0 => only.Picture,   // a named author was already compared
        _ => null,
    };

    public static string NameOf(IReadOnlyDictionary<string, InstalledMod> mods, string folder) => Short(mods.TryGetValue(folder, out var m) ? m.Name : folder);
    public static string Shown(Offer offer, InstalledMod mod) => Short(offer.DisplayName.Length > 0 ? offer.DisplayName : mod.Name);

    /// <summary>Names come from mod files, so they are cleaned and cut before they are shown.</summary>
    public static string Short(string text)
    {
        text = FeedText.Clean(text);
        return FeedText.Length(text) <= 100 ? text : string.Concat(text.EnumerateRunes().Take(99)) + "…";
    }
}

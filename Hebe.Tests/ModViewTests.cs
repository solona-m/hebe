using Hebe.Core;
using Hebe.Gui;
using Hebe.Settings;
using Hebe.Sources;
using Hebe.Updates;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

public class ModViewTests
{
    private static readonly SolonaFeed Feed = Make();
    private static SolonaFeed Make()
    {
        var root = new System.Text.Json.Nodes.JsonObject
        {
            ["schema"] = 1, ["download"] = "https://solona.art/dl/{slug}?update=1", ["hidden"] = new System.Text.Json.Nodes.JsonArray(), ["renames"] = new System.Text.Json.Nodes.JsonObject(),
            ["mods"] = new System.Text.Json.Nodes.JsonArray(FeedTests.Mod("iris", "Iris", "Iris - by Solona", "Solona", "2.0.0", FeedTests.Sha1, true, 9), FeedTests.Mod("bundle", "Bundle", "", "", "", FeedTests.Sha1, false, 9),
                FeedTests.Mod("twin", "Twin", "Twin - by Solona"), FeedTests.Mod("twin-2", "Twin", "Twin - by Solona")),
        };
        foreach (var m in root["mods"]!.AsArray()) m!["picture"] = PictureTests.Json($"img/{m["slug"]}/0-480.jpg?v=0123abcd");
        return SolonaFeed.Parse(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString()));
    }

    private static readonly DateTime Now = new(2037, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static Decision Decide(InstalledMod mod, ModRecord? record, HeliosphereRecord? copy = null) =>
        UpdateRules.Decide(new RuleInput(mod, mod.Heliosphere == null ? Feed.Match(mod, record?.ConfirmedKey) : Feed.MatchCopy(mod) is { } own ? new MatchResult.Found(own) : new MatchResult.None(), record, copy, new Dictionary<string, UpdateMode> { ["solona.art"] = UpdateMode.Automatic }, false, Now));

    private static ModView? View(string site = "https://solona.art/mods/iris/", string author = "Solona", string version = "1.0.0", ModRecord? record = null,
                                 bool newer = false, bool tried = false, UpdateProblem? problem = null, JobProgress? job = null)
    {
        var mod = new InstalledMod("Iris - by Solona", "Iris - by Solona", author, version, site);
        record ??= new();
        if (newer) record.BaselineSha = FeedTests.Sha2; else record.InstalledSha = FeedTests.Sha1;
        if (tried) (record.TriedSha, record.TriedAt) = (FeedTests.Sha1, Now);
        return ModViews.Of(mod, Decide(mod, record), problem, job, s => s);
    }

    private static string Buttons(ModView v) => string.Join(" ", new[] { v.CanUpdate ? "update" : "", v.CanReinstall ? "reinstall" : "", v.AsksAuthor ? "author" : "", v.CanAskAgain ? "again" : "",
        v.Suggestions.Count > 0 ? "suggest" : "", v.Page != null ? "page" : "", v.HasChoice ? "choice" : "" }.Where(b => b.Length > 0));

    [Fact] // [AC-hebe-core-8]
    public void ModView_PerState()
    {
        void Is(ModView? v, string text, string buttons) { Assert.Equal(text, v!.Text); Assert.Equal(buttons, Buttons(v)); }
        Is(View(version: "2.0.0"), "Hebe: up to date (2.0.0)", "reinstall choice");
        Is(View(version: ""), "Hebe: up to date", "reinstall choice");
        Is(View(newer: true), "Hebe: 2.0.0 is available", "update choice");
        Is(View(version: "2.0.0", newer: true), "Hebe: a new version is available", "update choice");
        Is(View(newer: true, job: new("downloading 40%", false, false)), "Hebe: downloading 40%", "choice");
        Is(View(newer: true, job: new("waiting: another plugin is using temporary settings", true, false)), "Hebe: waiting: another plugin is using temporary settings", "update choice");
        Is(View(newer: true, job: new("Close that window.", false, true)), "Close that window.", "choice");
        Is(View(newer: true, problem: UpdateProblem.Network), $"Hebe: the update didn't work: {UpdateProblems.Text(UpdateProblem.Network, "solona.art")}.", "update page choice");
        Is(View(newer: true, tried: true, problem: UpdateProblem.BadPack), $"Hebe: the update didn't work: {UpdateProblems.Text(UpdateProblem.BadPack, "solona.art")}.", "page choice");
        Is(View(newer: true, tried: true), "Hebe: the update didn't work today. Hebe tries again tomorrow.", "page choice");
        Is(View(author: "Someone", newer: true), "This copy says it is by Someone, not Solona. Update it from solona.art?", "author");
        Is(View(author: "Someone", version: "2.0.0", record: new() { AuthorAccepted = true }), "Hebe: up to date (2.0.0)", "reinstall choice");
        Is(View(site: "", newer: true), "Is this Iris from solona.art?", "suggest");
        Assert.Null(View(author: "Someone"));   // nothing newer, nothing to ask
        Assert.Null(View(site: ""));
        Is(View(site: "https://solona.art/mods/bundle/"), "Hebe can't update this mod by itself.", "page");
        Is(View(record: new() { Refused = true }), "Hebe leaves this copy alone, as you asked.", "again");
        Is(View(site: "", record: new() { Refused = true }), "Hebe leaves this copy alone, as you asked.", "again");
        Assert.Equal(UpdateMode.Never, View(record: new() { Choice = UpdateMode.Never })!.Choice);
    }

    [Fact] // [AC-update-ribbon-1] [AC-update-ribbon-2] [AC-update-ribbon-3] [EDGE-update-ribbon-1] [EDGE-update-ribbon-2] [EDGE-update-ribbon-3] [EDGE-update-ribbon-4] [EDGE-update-ribbon-5] [EDGE-update-ribbon-6] [EDGE-update-ribbon-7] [EDGE-update-ribbon-8]
    public void UpdateWaiting_PerState()
    {
        void Shows(ModView? v) => Assert.True(v!.UpdateWaiting, v.Text);
        void Not(ModView? v) => Assert.False(v!.UpdateWaiting, v.Text);
        ModRecord Chose(UpdateMode? mode) => new() { Choice = mode };
        Shows(View(newer: true));
        Shows(View(version: "2.0.0", newer: true));   // the same version, its file changed
        foreach (var job in new JobProgress[] { new("waiting for its turn", false, false), new("downloading 40%", false, false), new("waiting: in combat", true, false), new("Close that window.", false, true) })
        {
            Shows(View(newer: true, job: job));
            Not(View(version: "2.0.0", job: job));   // a reinstall is no update
            Not(View(newer: true, job: job, record: Chose(UpdateMode.Never)));
        }
        Shows(View(newer: true, problem: UpdateProblem.Network));
        Shows(View(newer: true, tried: true, problem: UpdateProblem.BadPack));
        Shows(View(newer: true, tried: true));
        Not(View(version: "2.0.0"));
        Not(View(version: "2.0.0", problem: UpdateProblem.Network));   // a reinstall that failed

        Shows(View(newer: true, record: Chose(UpdateMode.Automatic)));
        Shows(View(newer: true, record: Chose(UpdateMode.NotifyOnly)));
        var never = View(newer: true, record: Chose(UpdateMode.Never));
        Not(never);
        Assert.True(never!.CanUpdate);

        Not(View(site: "", newer: true));
        Shows(View(site: "", newer: true, record: new() { ConfirmedKey = "iris" }));
        Not(View(author: "Someone", newer: true));
        Shows(View(author: "Someone", newer: true, record: new() { AuthorAccepted = true }));
        Not(View(newer: true, record: new() { Refused = true }));
        Not(View(site: "https://solona.art/mods/bundle/", newer: true));
    }

    [Fact] // [AC-helio-redirect-5] [AC-helio-redirect-6] [AC-helio-redirect-11] [AC-update-ribbon-3] [EDGE-update-ribbon-8]
    public void Copy_PerState()
    {
        var mod = new InstalledMod("hs-iris", "[HS] Iris (Default)", "Solona", "1.0.0", "https://heliosphere.app/mod/abcd") { Heliosphere = new("solona.art", "id", "Iris", "1.0.0", "sha") };
        ModView? Of(bool newer = true, UpdateMode mode = UpdateMode.Automatic, HeldMove? held = null, bool moved = false, UpdateProblem? problem = null, bool tried = false, JobProgress? job = null, ModRecord? record = null)
        {
            record ??= new();
            if (tried) (record.TriedSha, record.TriedAt) = (FeedTests.Sha1, Now);
            var copy = new HeliosphereRecord { Moved = moved, Choice = mode };
            if (held != null) copy.Held["sha"] = held;
            var one = newer ? mod : mod with { Version = "3.0" };
            return ModViews.Of(one, Decide(one, record, copy), problem, job, s => s);
        }
        void Is(ModView? v, string text, bool button)
        {
            Assert.Equal(text, v!.Text);
            Assert.Equal(button, v.CanMove);
            Assert.True(v.HasChoice);
            Assert.False(v.CanUpdate || v.CanReinstall || v.NeedsAnswer || v.UpdateWaiting);
        }
        const string ready = "This mod is also on solona.art. Hebe can keep it up to date from there instead of Heliosphere.";
        const string never = "Heliosphere keeps this mod up to date, as you chose.", failed = "Hebe: the move to solona.art didn't work.";
        var bad = new HeldMove { Pack = FeedTests.Sha1 };
        var missing = new HeldMove { Pack = FeedTests.Sha1, Missing = [new("Top", "YAB S"), new("Feet", null), new("Long", new string('x', 150))] };
        Is(Of(), ready, true);
        Is(Of(mode: UpdateMode.NotifyOnly), ready, true);
        Assert.Null(Of(newer: false));
        Is(Of(mode: UpdateMode.Never), never, false);
        Is(Of(newer: false, mode: UpdateMode.Never), never, false);   // the way back stays open
        Is(Of(mode: UpdateMode.Never, held: bad, moved: true, job: new("updating", false, false)), never, false);
        Is(Of(job: new("waiting: the mod's folder was just changed", false, false), held: bad), "Hebe: waiting: the mod's folder was just changed", false);
        Is(Of(job: new("waiting: another plugin is using temporary settings", true, false)), "Hebe: waiting: another plugin is using temporary settings", true);
        Is(Of(job: new("Close that window.", false, true)), "Close that window.", false);
        Is(Of(held: bad, moved: true), failed, true);
        var lost = Of(held: missing, moved: true);
        Is(lost, $"This mod is also on solona.art, but that version doesn't have options you use: Top: YAB S; Feet: nothing chosen; Long: {new string('x', 99)}…. Hebe leaves it with Heliosphere unless you move it.", true);
        Assert.Equal(missing.Missing, lost!.Missing);   // the click carries the exact names
        Is(Of(problem: UpdateProblem.Network), $"Hebe: the update didn't work: {UpdateProblems.Text(UpdateProblem.Network, "solona.art")}.", true);
        Is(Of(problem: UpdateProblem.Mismatch, tried: true, moved: true), $"Hebe: the update didn't work: {UpdateProblems.Text(UpdateProblem.Mismatch, "solona.art")}.", false);
        Is(Of(tried: true), "Hebe: the update didn't work today. Hebe tries again tomorrow.", false);
        Is(Of(held: missing, tried: true), "Hebe: the update didn't work today. Hebe tries again tomorrow.", false);   // no button that does nothing
        Is(Of(moved: true), "Hebe has moved this mod to solona.art before, so it leaves this copy with Heliosphere.", true);
        Assert.True(Of(record: new() { Refused = true })!.CanAskAgain);
        Assert.Null(Decide(mod, null).Picture);
    }

    [Fact] // [AC-helio-redirect-7]
    public void MovedNotice_SaysWhereItUpdatesFrom()
    {
        Assert.Equal("Mod now updates from solona.art", NoticeText.MovedTitle("solona.art", 1));
        Assert.Equal("3 mods now update from solona.art", NoticeText.MovedTitle("solona.art", 3));
        Assert.Equal("Iris\nIt came from Heliosphere. You'll see it after a redraw or a zone change.", NoticeText.Moved([("f", "Iris")]));
        Assert.Equal("Iris\nRose\nThey came from Heliosphere. You'll see it after a redraw or a zone change.", NoticeText.Moved([("f", "Iris"), ("g", "Rose")]));
    }

    private static string? PictureOf(string site = "https://solona.art/mods/iris/", string name = "Iris - by Solona", string author = "Solona", ModRecord? record = null)
    {
        var mod = new InstalledMod("folder", name, author, "9.0.0", site);
        return Decide(mod, record).Picture?.Slug;
    }

    [Fact] // [AC-hebe-previews-7]
    public void Picture_WhenNameAndAuthorOrAddressSaySo()
    {
        Assert.Equal("iris", PictureOf());
        Assert.Equal("iris", PictureOf(record: new() { Choice = UpdateMode.Never }));
        Assert.Equal("iris", PictureOf(author: "Someone", record: new() { AuthorAccepted = true }));
        Assert.Equal("bundle", PictureOf("https://solona.art/mods/bundle/", author: ""));   // one Hebe can't update
        Assert.Equal("iris", PictureOf(""));   // older copies: by name and author, nothing newer, nothing asked
        Assert.Equal("iris", PictureOf("", author: "", record: new() { ConfirmedKey = "iris" }));
        Assert.Null(PictureOf(record: new() { Refused = true }));
        Assert.Null(PictureOf("", record: new() { Refused = true }));
        Assert.Null(PictureOf(author: "Someone"));
        Assert.Null(PictureOf("", author: "Someone"));
        Assert.Null(PictureOf("", author: ""));
        Assert.Null(PictureOf("", name: "Twin - by Solona"));   // two mods share it
        Assert.Equal("iris", PictureOf("https://example.com/"));   // an older copy that names another page
        Assert.Null(PictureOf("https://example.com/", name: "Other"));
    }

    [Fact] // [AC-hebe-core-8]
    public void UnknownMod_HasNoView_EvenWhenRefused()
    {
        var mod = new InstalledMod("Other", "Other", "Someone", "1", "https://example.com/");
        Assert.Null(ModViews.Of(mod, Decide(mod, new() { Refused = true }), null, null, s => s));
    }
}

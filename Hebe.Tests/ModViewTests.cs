using Hebe.Gui;
using Hebe.Sources;
using Hebe.Tests.Support;
using Hebe.Updates;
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

    private static ModView? View(string site = "https://solona.art/mods/iris/", string author = "Solona", string version = "1.0.0", ModRecord? record = null,
                                 bool newer = false, bool tried = false, UpdateProblem? problem = null, JobProgress? job = null)
    {
        var mod = new InstalledMod("Iris - by Solona", "Iris - by Solona", author, version, site);
        return ModViews.Of(new ModFacts(mod, Feed.Match(mod, record?.ConfirmedKey), record, newer, tried, problem, job), "solona.art");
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
        Is(View(newer: true, problem: UpdateProblem.Network), $"Hebe: the update didn't work: {UpdateProblems.Text(UpdateProblem.Network)}.", "update page choice");
        Is(View(newer: true, tried: true, problem: UpdateProblem.BadPack), $"Hebe: the update didn't work: {UpdateProblems.Text(UpdateProblem.BadPack)}.", "page choice");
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

    private static string? PictureOf(string site = "https://solona.art/mods/iris/", string name = "Iris - by Solona", string author = "Solona", ModRecord? record = null)
    {
        var mod = new InstalledMod("folder", name, author, "9.0.0", site);
        return ModViews.PictureOf(mod, Feed.Match(mod, record?.ConfirmedKey), record)?.Slug;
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
        Assert.Null(ModViews.Of(new ModFacts(mod, Feed.Match(mod, null), new() { Refused = true }, false, false, null, null), "solona.art"));
    }
}

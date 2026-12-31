using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Hebe.Core;
using Hebe.Settings;
using Hebe.Sources;
using Hebe.Tests.Support;
using Hebe.Updates;
using Xunit;
using Old = Hebe.Tests.Before;

namespace Hebe.Tests;

public class DecisionTests
{
    private static readonly DateTime Now = new(2037, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly byte[] Bytes = List();
    private static readonly SolonaFeed Feed = SolonaFeed.Parse(Bytes);

    private static byte[] List()
    {
        JsonObject With(JsonObject m, bool ask = false) { m["picture"] = PictureTests.Json($"img/{m["slug"]}/0-480.jpg?v=0123abcd"); if (ask) m["askBeforeMove"] = true; return m; }
        return Encoding.UTF8.GetBytes(new JsonObject
        {
            ["schema"] = 1, ["download"] = "https://solona.art/dl/{slug}?update=1", ["hidden"] = new JsonArray(), ["renames"] = new JsonObject(),
            ["mods"] = new JsonArray(With(FeedTests.Mod("iris", "Iris", "Iris - by Solona", "Solona", "2.0.0", FeedTests.Sha1, true, 9)), With(FeedTests.Mod("rose", "Rose", "Rose - by Solona", "Solona", "2.0.0", FeedTests.Sha1, true, 9), true),
                With(FeedTests.Mod("bundle", "Bundle", "", "", "", FeedTests.Sha1, false, 9)), With(FeedTests.Mod("fixed", "Fixed", "Fixed", "Solona", "2.0.0", FeedTests.Sha1, false, 9)),
                With(FeedTests.Mod("twin", "Twin", "Twin", "Solona", "2.0.0", FeedTests.Sha1, true, 9)), With(FeedTests.Mod("twin-2", "Twin", "Twin", "Solona", "2.0.0", FeedTests.Sha2, true, 9))),
        }.ToJsonString());
    }

    private static MatchResult Match(InstalledMod mod, string? confirmed) =>
        mod.Heliosphere == null ? Feed.Match(mod, confirmed) : Feed.MatchCopy(mod) is { } own ? new MatchResult.Found(own) : new MatchResult.None();

    private static readonly (bool, bool)?[] Jobs = [null, (false, false), (true, false), (false, true)];
    private static readonly Old.UpdateMode?[] Choices = [null, Old.UpdateMode.Automatic, Old.UpdateMode.NotifyOnly, Old.UpdateMode.Never];
    private static readonly Func<Old.ModRecord, Old.ModRecord>[] Tried =
    [
        r => r, r => { (r.TriedSha, r.TriedAt) = (FeedTests.Sha1, Now.AddHours(-23)); return r; }, r => { (r.TriedSha, r.TriedAt) = (FeedTests.Sha1, Now.AddHours(-24)); return r; },
        r => { (r.TriedSha, r.TriedAt) = (FeedTests.Sha1, Now.AddHours(1)); return r; }, r => { (r.TriedSha, r.TriedAt) = (FeedTests.Sha2, Now); return r; },
    ];

    private static Decision Today(InstalledMod mod, Old.Configuration c, bool queued)
    {
        var modes = new Dictionary<string, UpdateMode> { ["solona.art"] = c.SourceModes.TryGetValue("solona.art", out var m) && m != Old.UpdateMode.Never ? (UpdateMode)(int)m : UpdateMode.Automatic };
        var record = Same.Today(c.Mods.GetValueOrDefault(mod.Folder));
        return UpdateRules.Decide(new RuleInput(mod, Match(mod, record?.ConfirmedKey), record, mod.Heliosphere is { } h ? Same.Today(c.Heliosphere.GetValueOrDefault(h.Id)) : null, modes, queued, Now));
    }

    private static void Compare(IEnumerable<Func<(InstalledMod, Old.InstalledMod, Func<Old.Configuration>)>> cases, int atLeast)
    {
        var wrong = new ConcurrentBag<string>();
        int count = 0;
        var feed = new Old.Feed(Old.SolonaFeed.Parse(Bytes));
        Parallel.ForEach(cases, make =>
        {
            var (mod, was, config) = make();
            foreach (var job in Jobs)
            {
                var c = config();
                bool matched = Match(mod, c.Mods.GetValueOrDefault(mod.Folder)?.ConfirmedKey) is MatchResult.Found;
                if (job != null && !matched) continue;
                Interlocked.Increment(ref count);
                if (wrong.Count < 5 && Same.Differs(Today(mod, c, job != null), mod, feed, config, was, job, Now) is { } differs) wrong.Add($"{job}: {differs}");
            }
        });
        Assert.True(wrong.IsEmpty, string.Join("\n", wrong));
        Assert.True(count > atLeast, $"{count}");
    }

    [Fact] // [AC-sources-6] [EDGE-sources-43]
    public void SameAsBefore() => Compare(
        from place in new[] { ("https://solona.art/mods/iris/", "Iris - by Solona"), ("https://solona.art/mods/bundle/", "Bundle"), ("https://solona.art/mods/gone/", "Iris - by Solona"),
                              ("", "Iris - by Solona"), ("", "Twin"), ("", "Fixed"), ("", "Other") }
        from author in new[] { "Solona", "Someone", "" }
        from version in new[] { "1.0.0", "2.0.0", "3.0", "beta" }
        from hash in new (string?, string?)[] { (null, null), (FeedTests.Sha1, "iris"), (FeedTests.Sha1, null), (FeedTests.Sha2, "iris"), (FeedTests.Sha2, null), (FeedTests.Sha2, "rose") }
        from installed in new[] { null, FeedTests.Sha1 }
        from refused in new[] { false, true }
        from accepted in new[] { false, true }
        from confirmed in new[] { null, "iris", "gone" }
        from tried in Tried
        from choice in Choices
        select (Func<(InstalledMod, Old.InstalledMod, Func<Old.Configuration>)>)(() =>
        {
            // the site's own setting goes round with the others, so every pair is met
            var site = Choices[(author.Length + version.Length + (hash.Item1?[0] ?? 0) + (installed?.Length ?? 0) + (int)(choice ?? 0)) % 4];
            return (new InstalledMod("m", place.Item2, author, version, place.Item1), new Old.InstalledMod("m", place.Item2, author, version, place.Item1), () =>
            {
                var c = new Old.Configuration();
                if (site is { } s) c.SourceModes["solona.art"] = s;
                c.Mods["m"] = tried(new() { BaselineSha = hash.Item1, BaselineKey = hash.Item2, InstalledSha = installed, Refused = refused, AuthorAccepted = accepted, ConfirmedKey = confirmed, Choice = choice });
                return c;
            });
        }), 100_000);

    [Fact] // [AC-sources-6] [EDGE-sources-44]
    public void SameAsBefore_Copies() => Compare(
        from name in new[] { "Iris", "Rose", "Twin", "Fixed", "Nobody" }
        from versions in new[] { ("1.0", "1.0"), ("2.0", "2.0"), ("3.0", "1.0"), ("1.0", "3.0"), ("beta", "1.0") }
        from site in Choices
        from refused in new[] { false, true }
        from tried in Tried
        from older in Choices
        from choice in Choices
        from moved in new[] { false, true }
        from held in new[] { "", "failed", "loses", "other pack", "other copy" }
        select (Func<(InstalledMod, Old.InstalledMod, Func<Old.Configuration>)>)(() =>
        {
            const string web = "https://heliosphere.app/mod/abcd";
            return (new InstalledMod("m", $"[HS] {name}", "Solona", versions.Item2, web) { Heliosphere = new("solona.art", "id", name, versions.Item1, "mine") },
                    new Old.InstalledMod("m", $"[HS] {name}", "Solona", versions.Item2, web) { Heliosphere = new("id", name, versions.Item1, "mine") }, () =>
            {
                var c = new Old.Configuration();
                if (site is { } s) c.SourceModes["solona.art"] = s;
                c.Mods["m"] = tried(new() { Refused = refused, Choice = older });
                var copy = c.Heliosphere["id"] = new() { Moved = moved, Choice = choice };
                if (held.Length > 0)
                    copy.Held[held == "other copy" ? "theirs" : "mine"] = new() { Pack = held == "other pack" ? FeedTests.Sha2 : FeedTests.Sha1, Missing = held == "loses" ? [new("Size", "Large")] : [] };
                return c;
            });
        }), 100_000);

    /// <summary>The gate before a build may run on the player's own mods. A difference names folders, so its output stays private.</summary>
    [RealLibraryFact] // [AC-sources-1] [AC-sources-6]
    [Trait("Speed", "Slow")]
    public void RealLibrary_SameAsBefore()
    {
        string folder = Path.GetFullPath(RealLibraryFactAttribute.Folder!);
        Assert.DoesNotContain("pluginConfigs", folder, StringComparison.OrdinalIgnoreCase);
        var files = new[] { "hebe.json", "updates.json", "library.txt" }.Select(f => Path.Combine(folder, f)).ToArray();
        var content = files.Select(File.ReadAllBytes).ToArray();
        string root = File.ReadAllText(files[2]).Trim();
        var names = new DirectoryInfo(root).EnumerateDirectories().Where(d => !d.Attributes.HasFlag(FileAttributes.Hidden)).Select(d => d.Name).ToList();

        var now = DateTime.UtcNow;
        // nothing reaches the network: the list comes from the file, and any other request fails
        using var sources = FakeSite.OnlySolonaArt(new FakeHttp(r => r.RequestUri == SolonaArtSource.FeedAddress ? FakeHttp.Bytes(content[1]) : throw new InvalidOperationException(r.RequestUri!.AbsoluteUri)));
        sources.All[0].Refresh(default).GetAwaiter().GetResult();
        var before = new Old.InstalledMods().Read(root, names);
        var today = new InstalledMods(sources).Read(root, names);
        Assert.Equal(before.Keys.Order(), today.Keys.Order());
        var oldFeed = new Old.Feed(Old.SolonaFeed.Parse(content[1]));
        var settings = Configuration.Parse(content[0]);
        var modes = new Dictionary<string, UpdateMode> { ["solona.art"] = settings.SourceModes.GetValueOrDefault("solona.art", UpdateMode.Automatic) };
        var wrong = new List<string>();
        var verdicts = new SortedDictionary<string, int>();
        List<string> starts = [], news = [];
        foreach (var (name, mod) in today)
        {
            var record = settings.Mods.GetValueOrDefault(name);
            var d = UpdateRules.Decide(new RuleInput(mod, sources.Match(mod, record), record, mod.Heliosphere is { } h ? settings.Heliosphere.GetValueOrDefault(h.Id) : null, modes, false, now));
            verdicts[d.Verdict.ToString()] = verdicts.GetValueOrDefault(d.Verdict.ToString()) + 1;
            if (d.StartsByItself) starts.Add(name);
            if (d.Announces) news.Add(name);
            if (Same.Differs(d, mod, oldFeed, () => Old.Configuration.Load(files[0], ["solona.art"], _ => { }), before[name], null, now) is { } differs) wrong.Add(differs);
        }
        File.WriteAllText(Path.Combine(folder, "result.txt"), $"{today.Count} mods; {string.Join(", ", verdicts.Select(v => $"{v.Key} {v.Value}"))}\nstarts: {string.Join(" | ", starts)}\nannounced: {string.Join(" | ", news)}\n");
        Assert.True(wrong.Count == 0, $"{wrong.Count} differ\n{string.Join("\n", wrong.Take(20))}");
        Assert.Equal(content, files.Select(File.ReadAllBytes));
    }

    // ---- by hand

    private static Decision Of(string site = "https://solona.art/mods/iris/", string name = "Iris - by Solona", string author = "Solona", string version = "1.0.0", ModRecord? record = null, UpdateMode mode = UpdateMode.Automatic)
    {
        var mod = new InstalledMod("m", name, author, version, site);
        return UpdateRules.Decide(new RuleInput(mod, Match(mod, record?.ConfirmedKey), record, null, new Dictionary<string, UpdateMode> { ["solona.art"] = mode }, false, Now));
    }

    [Fact] // [AC-sources-5]
    public void EveryState_ByHand()
    {
        void Is(Decision d, Verdict verdict, bool mayStart, bool byItself, bool announces) => Assert.Equal((verdict, mayStart, byItself, announces), (d.Verdict, d.MayStart, d.StartsByItself, d.Announces));
        Is(Of(), Verdict.Newer, true, true, false);
        Is(Of(mode: UpdateMode.NotifyOnly), Verdict.Newer, true, false, true);
        Is(Of(record: new() { Choice = UpdateMode.Never }), Verdict.Newer, true, false, false);   // the button still works
        Is(Of(record: new() { Choice = UpdateMode.Automatic }, mode: UpdateMode.NotifyOnly), Verdict.Newer, true, true, false);
        Is(Of(version: "2.0.0"), Verdict.UpToDate, true, false, false);   // reinstall
        Is(Of(record: new() { TriedSha = FeedTests.Sha1, TriedAt = Now }), Verdict.Newer, false, false, false);
        Is(Of(author: "Someone"), Verdict.AskAuthor, false, false, false);
        Is(Of(author: "Someone", record: new() { AuthorAccepted = true }), Verdict.Newer, true, true, false);
        Is(Of(site: "https://solona.art/mods/bundle/"), Verdict.CannotUpdate, false, false, false);
        Is(Of(site: ""), Verdict.AskWhich, false, false, false);
        Is(Of(site: "", record: new() { ConfirmedKey = "iris" }), Verdict.Newer, true, true, false);
        Is(Of(record: new() { Refused = true }), Verdict.LeftAlone, false, false, false);
        Is(Of(site: "", name: "Other"), Verdict.NotOurs, false, false, false);
    }

    [Fact] // [EDGE-sources-45]
    public void OtherAuthorOfAModHebeCantUpdate_NoPicture()
    {
        var d = Of(site: "https://solona.art/mods/fixed/", author: "Someone");
        Assert.Equal((Verdict.CannotUpdate, null), (d.Verdict, d.Picture));
        Assert.NotNull(Of(site: "https://solona.art/mods/fixed/").Picture);
    }

    [Fact] // [EDGE-sources-8] [EDGE-sources-42]
    public void WhatWasRememberedForAnotherSite_DoesntCount()
    {
        ModRecord Other() => new() { Source = "other.site", Refused = true, AuthorAccepted = true, BaselineSha = FeedTests.Sha2, TriedSha = FeedTests.Sha1, TriedAt = Now, Choice = UpdateMode.NotifyOnly };
        var d = Of(version: "2.0.0", record: Other());
        Assert.Equal((Verdict.UpToDate, true, UpdateMode.NotifyOnly, false), (d.Verdict, d.Remember, d.Mode, d.TriedToday));   // the old site's hash would make it newer
        Assert.Equal(Verdict.AskAuthor, Of(author: "Someone", record: Other()).Verdict);
        var installed = Other();
        installed.InstalledSha = FeedTests.Sha1;
        Assert.Equal(Verdict.UpToDate, Of(record: installed).Verdict);   // the same file, wherever it came from
        // a question doesn't overwrite another site's record, and "leave it alone" holds for every site's question
        Assert.Equal((Verdict.LeftAlone, false), (Of(site: "", record: Other()).Verdict, Of(site: "", record: Other()).Remember));
        var asked = Other();
        asked.Refused = false;
        Assert.Equal((Verdict.AskWhich, false), (Of(site: "", record: asked).Verdict, Of(site: "", record: asked).Remember));
    }

    [Fact] // [AC-sources-5]
    public void ButtonExactlyWhenItWorks()
    {
        int seen = 0;
        foreach (var site in new[] { "https://solona.art/mods/iris/", "https://solona.art/mods/bundle/", "", "https://heliosphere.app/mod/a" })
            foreach (var author in new[] { "Solona", "Someone" })
                foreach (var version in new[] { "1.0", "2.0.0", "3.0" })
                    foreach (var choice in new UpdateMode?[] { null, UpdateMode.NotifyOnly, UpdateMode.Never })
                        foreach (var tried in new[] { false, true })
                            foreach (var problem in new UpdateProblem?[] { null, UpdateProblem.Network, UpdateProblem.BadPack })
                                foreach (var job in new[] { null, new JobProgress("x", true, false), new JobProgress("x", false, false), new JobProgress("x", true, true) })
                                {
                                    var mod = new InstalledMod("m", "Iris - by Solona", author, version, site) { Heliosphere = site.Contains("helio") ? new("solona.art", "id", "Iris", version, "s") : null };
                                    var record = new ModRecord { Choice = choice, TriedSha = tried ? FeedTests.Sha1 : null, TriedAt = Now };
                                    var d = UpdateRules.Decide(new RuleInput(mod, Match(mod, null), record, null, new Dictionary<string, UpdateMode>(), job != null, Now));
                                    if (ModViews.Of(mod, d, problem, job, "solona.art") is not { HasChoice: true } v || d.Verdict == Verdict.StaysWithHeliosphere) { Assert.False(d.MayStart); continue; }
                                    seen++;
                                    Assert.Equal(job != null ? job.CanSkipTheWait && !job.HeldUp : d.MayStart, v.CanUpdate || v.CanReinstall || v.CanMove);
                                }
        Assert.True(seen > 300, $"{seen}");
    }
}

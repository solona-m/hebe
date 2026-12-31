using System.Text;
using Hebe.Core;
using Hebe.Gui;
using Hebe.Settings;
using Hebe.Sources;
using Hebe.Updates;
using Hebe.Tests.Support;
using Xunit;
using Old = Hebe.Tests.Before;

namespace Hebe.Tests;

/// <summary>
/// The real updater against the frozen rule of 2612.32: one library with every kind of mod, record and setting, taken through
/// first sight, every button, a new pack and a pack that is taken back. It is in combat all the time, so nothing is swapped.
/// </summary>
public partial class UpdaterTests
{
    private const string HelioWeb = "https://heliosphere.app/mod/abcd";

    private sealed record Case(string Folder, PackBuilder Pack, Old.ModRecord? Record, string? Id = null, Old.HeliosphereRecord? Copy = null);

    private static string Hash(string text) => PackBuilder.Sha(Encoding.UTF8.GetBytes(text));

    private static List<Case> Library(Site s)
    {
        string iris = PackBuilder.Sha(s.Packs["iris"]);
        var at = s.Now.AddHours(-1);
        var records = new Dictionary<string, Func<Old.ModRecord?>>
        {
            ["new"] = () => null,
            ["empty"] = () => new(),
            ["refused"] = () => new() { Refused = true },
            ["accepted"] = () => new() { AuthorAccepted = true },
            ["confirmed"] = () => new() { ConfirmedKey = "iris" },
            ["confirmed gone"] = () => new() { ConfirmedKey = "gone" },
            ["same hash"] = () => new() { BaselineSha = iris, BaselineKey = "iris" },
            ["other hash"] = () => new() { BaselineSha = Hash("x"), BaselineKey = "iris" },
            ["old hash"] = () => new() { BaselineSha = Hash("x") },
            ["hash of another"] = () => new() { BaselineSha = Hash("x"), BaselineKey = "rose" },
            ["installed"] = () => new() { BaselineSha = iris, InstalledSha = iris },
            ["tried"] = () => new() { TriedSha = iris, TriedAt = at },
            ["tried long ago"] = () => new() { TriedSha = iris, TriedAt = at.AddDays(-2) },
            ["never"] = () => new() { Choice = Old.UpdateMode.Never },
            ["notify"] = () => new() { Choice = Old.UpdateMode.NotifyOnly },
            ["automatic"] = () => new() { Choice = Old.UpdateMode.Automatic, AuthorAccepted = true },
        };
        // its finished pack waits for the end of combat, so nothing else is ever downloaded
        var cases = new List<Case> { new("first", new PackBuilder { Name = "First", Version = "1.0", Website = "https://solona.art/mods/first/" }, new() { Choice = Old.UpdateMode.Automatic }) };
        foreach (var (site, name) in new[] { ("https://solona.art/mods/iris/", Iris), ("", Iris), ("https://example.com/", Iris), ("https://solona.art/mods/bundle/", "Bundle"),
                                             ("https://solona.art/mods/gone/", Iris), ("", "Twin"), ("", "Other"), ("https://solona.art/mods/older/", "Older") })
            foreach (var author in new[] { "Solona", "Someone", "" })
                foreach (var version in new[] { "1.0.0", "2.0.0", "3.0", "beta" })
                    foreach (var (what, record) in records)
                    {
                        if (cases.Count % 3 != 0 && version == "3.0" && what is "empty" or "confirmed gone" or "tried long ago") continue;
                        cases.Add(new Case($"mod {cases.Count} {what}", new PackBuilder { Name = name, Author = author, Version = version, Website = site }, record()));
                    }
        var copies = new Dictionary<string, Func<Old.HeliosphereRecord?>>
        {
            ["new"] = () => null,
            ["moved"] = () => new() { Moved = true },
            ["never"] = () => new() { Choice = Old.UpdateMode.Never },
            ["notify"] = () => new() { Choice = Old.UpdateMode.NotifyOnly },
            ["automatic"] = () => new() { Choice = Old.UpdateMode.Automatic, Moved = true },
            ["failed"] = () => new() { Held = { [""] = new() { Pack = iris } } },
            ["loses"] = () => new() { Moved = true, Held = { [""] = new() { Pack = iris, Missing = [new("Size", "Large")] } } },
            ["held for another pack"] = () => new() { Held = { [""] = new() { Pack = Hash("x") } } },
        };
        foreach (var name in new[] { "Iris", "Rose", "Bundle", "Twin", "Nobody" })
            foreach (var (marker, meta) in new[] { ("1.0.0", "1.0.0"), ("2.0.0", "2.0.0"), ("3.0", "1.0"), ("1.0", "3.0") })
                foreach (var (what, copy) in copies)
                    foreach (var kind in new[] { "new", "refused", "never", "tried" })
                    {
                        string id = $"id-{cases.Count}";
                        cases.Add(new Case($"hs-{cases.Count}-{what}-{kind}", new PackBuilder { Version = meta }.FromHeliosphere(name, marker, id), records[kind](), id, copy()));
                    }
        return cases;
    }

    private static string Show(bool update, bool reinstall, bool move, bool author, bool again, bool choice, bool waiting, string text, string missing, string suggestions, string? page, string? chosen) =>
        (text.StartsWith("Hebe: waiting") || text.StartsWith("Hebe: downloading") ? "JOB" : text) + $" |{(update ? " update" : "")}{(reinstall ? " reinstall" : "")}{(move ? " move" : "")}{(author ? " author" : "")}"
        + $"{(again ? " again" : "")}{(choice ? " choice " + chosen : "")}{(waiting ? " tag" : "")} | {missing} | {suggestions} | {page}";

    private static string Show(Old.ModView? v) => v == null ? "nothing" : Show(v.CanUpdate, v.CanReinstall, v.CanMove, v.AsksAuthor, v.CanAskAgain, v.HasChoice, v.UpdateWaiting, v.Text,
        string.Join(",", v.Missing.Select(m => m.Group + ":" + m.Option)), string.Join(",", v.Suggestions.Select(o => o.Key + " " + o.Version)), v.Page, v.Choice?.ToString());

    private static string Show(ModView? v) => v == null ? "nothing" : Show(v.CanUpdate, v.CanReinstall, v.CanMove, v.AsksAuthor, v.CanAskAgain, v.HasChoice, v.UpdateWaiting, v.Text,
        string.Join(",", v.Missing.Select(m => m.Group + ":" + m.Option)), string.Join(",", v.Suggestions.Select(o => o.Key + " " + o.Version)), v.Page, v.Choice?.ToString());

    [Trait("Speed", "Slow")]
    [Theory] // [AC-sources-6] [EDGE-sources-43] [EDGE-sources-44]
    [InlineData(null)]
    [InlineData("Automatic")]
    [InlineData("NotifyOnly")]
    [InlineData("Never")]
    public void Updater_DoesWhat2612_32_Did(string? mode)
    {
        using var s = new Site { NotNow = "in combat" };
        foreach (var (slug, name, version) in new[] { ("iris", Iris, "2.0.0"), ("rose", "Rose - by Solona", "2.0.0"), ("twin", "Twin", "2.0.0"), ("twin-2", "Twin", "2.0.0"), ("older", "Older", "1.0"), ("first", "First", "2.0.0") })
        {
            var pack = V2(name, $"https://solona.art/mods/{slug}/");
            pack.Version = version;
            s.Publish(slug, pack).Picture(slug, "0123abcd");
        }
        s.Publish("bundle", V2("Bundle", "https://solona.art/mods/bundle/"), auto: false).Picture("bundle", "0123abcd");
        void Entry(string slug, string field, System.Text.Json.Nodes.JsonNode value) => s.Feed["mods"]!.AsArray().Single(m => m!["slug"]!.GetValue<string>() == slug)![field] = value;
        Entry("rose", "askBeforeMove", true);

        var before = new Old.Configuration();
        if (mode != null) before.SourceModes["solona.art"] = Enum.Parse<Old.UpdateMode>(mode);
        foreach (var c in Library(s))
        {
            s.Install(c.Pack, c.Folder);
            if (c.Record != null) before.Mods[c.Folder] = c.Record;
            if (c.Copy == null) continue;
            if (c.Copy.Held.Remove("", out var held)) c.Copy.Held[Old.OtherManagers.MarkerSha(Path.Combine(s.Mods, c.Folder))!] = held;
            before.Heliosphere[c.Id!] = c.Copy;
        }
        Assert.True(before.Save(s.ConfigFile));
        s.Config = Configuration.Load(s.ConfigFile, ["solona.art"], _ => { });

        var installed = new Old.InstalledMods().Read(s.Mods, s.Sim.Mods().Keys.ToList());
        Assert.True(installed.Count > 1500, $"{installed.Count}");
        List<Old.Job> jobs = [];
        var announced = new HashSet<(string, string?)>();
        int started = 0, news = 0;

        void Compare(string when, Action<Old.Rule>? press = null)
        {
            var feed = new Old.Feed(Old.SolonaFeed.Parse(Encoding.UTF8.GetBytes(s.Feed.ToJsonString())));
            var rule = new Old.Rule(feed, before, installed.Values, jobs, s.Now);
            if (press == null) rule.Decide(); else press(rule);
            jobs = rule.jobs;
            started += jobs.Count;
            foreach (var (folder, _) in rule.notices.News)
                if (announced.Add((folder, feed.Match(installed[folder], before.Mods.GetValueOrDefault(folder)?.ConfirmedKey) is Old.MatchResult.Found f ? f.Offer.Sha256 : null))) news++;
            var wrong = new List<string>();
            foreach (var mod in installed.Values)
            {
                bool job = jobs.Any(j => j.Mod.Folder == mod.Folder);
                var facts = rule.Facts(mod, job ? new Old.JobProgress("waiting for its turn", false, false) : null);
                string old = $"{Show(Old.ModViews.Of(facts, "solona.art"))} | {Old.ModViews.PictureOf(mod, facts.Match, facts.Record)?.Src}", now = $"{Show(s.View(mod.Folder))} | {Address(s, mod.Folder)}";
                if (old != now) wrong.Add($"{mod.Folder}:\n  old {old}\n  new {now}");
                var (was, known) = (before.Mods.GetValueOrDefault(mod.Folder), s.Config.Mods.GetValueOrDefault(mod.Folder));
                if ((was?.BaselineSha, was?.BaselineKey) != (known?.BaselineSha, known?.BaselineKey)) wrong.Add($"{mod.Folder}: remembers {known?.BaselineKey} {known?.BaselineSha}, not {was?.BaselineKey} {was?.BaselineSha}");
            }
            Assert.True(wrong.Count == 0, $"{when}: {wrong.Count} differ\n{string.Join("\n", wrong.Take(8))}");
        }

        s.Begin().Run(1.5);
        Compare("first sight");
        foreach (var mod in installed.Values)
            if (mod.Heliosphere == null) s.Updater.Update(mod.Folder); else s.Updater.Move(mod.Folder, []);
        s.Run(1.5);
        Compare("every button", r => { foreach (var mod in installed.Values) r.Press(mod.Folder, []); });

        var next = V2();
        next.Version = "2.5";
        s.Publish("iris", next).Picture("iris", "4567abcd");
        Entry("iris", "askBeforeMove", true);
        s.Now += TimeSpan.FromHours(5);
        s.Run(1.5);
        Compare("a new pack");

        Entry("iris", "auto", false);
        Entry("rose", "auto", false);
        s.Now += TimeSpan.FromHours(5);
        s.Run(1.5);
        Compare("taken back");

        Assert.Equal(news, s.Notices.Said.Where(n => n.StartsWith("available ")).Sum(n => n.Split(',').Length));
        Assert.True(started > 100, $"{started}");
        Assert.Equal(1, s.Downloads);
        Assert.Empty(s.Sim.Writes);
    }

    private static string? Address(Site s, string folder) => s.Updater.PictureOf(folder)?.Src;
}

using Hebe.Core;
using Hebe.Settings;
using Hebe.Tests.Support;
using Xunit;
using Old = Hebe.Tests.Before;

namespace Hebe.Tests;

public class ConfigurationTests
{
    /// <summary>As 2612.32 wrote it.</summary>
    private const string Version1 = """
        {
          "Version": 1,
          "SourceModes": { "solona.art": "NotifyOnly" },
          "Mods": {
            "hash": { "BaselineSha": "aa" },
            "hash and key": { "Choice": "Never", "BaselineSha": "bb", "BaselineKey": "iris", "InstalledSha": "bb" },
            "refused": { "Refused": true },
            "accepted": { "AuthorAccepted": true },
            "confirmed": { "ConfirmedKey": "rose" },
            "tried": { "TriedSha": "cc", "TriedAt": "2026-12-01T10:00:00Z" },
            "choice": { "Choice": "NotifyOnly" },
            "waits": { "WaitingSince": "2026-12-01T10:00:00Z" },
            "empty": {}
          },
          "Heliosphere": { "id": { "Moved": true, "Choice": "Never", "Held": { "m": { "Pack": "dd", "Missing": [ { "Group": "Size", "Option": "Large" } ] } } } },
          "HidePictures": true
        }
        """;

    private static SettingsStore Open(TempFolder t) => new(t["hebe.json"], ["solona.art"], () => new DateTime(2037, 1, 1, 0, 0, 0, DateTimeKind.Utc), _ => { });
    private static Configuration OnDisk(TempFolder t) => Configuration.Parse(File.ReadAllBytes(t["hebe.json"]));

    [Fact] // [AC-sources-1] [EDGE-sources-1]
    public void Version1_BecomesSolonaArts()
    {
        using var t = new TempFolder();
        File.WriteAllText(t["hebe.json"], Version1);
        var before = File.ReadAllBytes(t["hebe.json"]);
        Open(t).Tick();
        Assert.Equal(before, File.ReadAllBytes(t["hebe.v1.json"]));
        Assert.False(File.Exists(t["hebe.v1.json.tmp"]));
        var c = OnDisk(t);
        Assert.Equal((2, UpdateMode.NotifyOnly, true), (c.Version, c.SourceModes["solona.art"], c.HidePictures));
        Assert.Equal(9, c.Mods.Count);
        foreach (var name in new[] { "hash", "hash and key", "refused", "accepted", "confirmed", "tried" }) Assert.Equal("solona.art", c.Mods[name].Source);
        foreach (var name in new[] { "choice", "waits", "empty" }) Assert.Null(c.Mods[name].Source);
        Assert.Equal(("aa", null), (c.Mods["hash"].BaselineSha, c.Mods["hash"].BaselineKey));
        var r = c.Mods["hash and key"];
        Assert.Equal((UpdateMode.Never, "bb", "iris", "bb"), (r.Choice, r.BaselineSha, r.BaselineKey, r.InstalledSha));
        Assert.True(c.Mods["refused"].Refused && c.Mods["accepted"].AuthorAccepted && c.Mods["confirmed"].ConfirmedKey == "rose" && c.Mods["tried"].TriedAt != null);
        Assert.True(c.Heliosphere["id"].Moved);
        Assert.Equal([new LostChoice("Size", "Large")], c.Heliosphere["id"].Held["m"].Missing);
    }

    [Fact] // [EDGE-sources-2]
    public void NoBackup_NoSave()
    {
        using var t = new TempFolder();
        File.WriteAllText(t["hebe.json"], Version1);
        Directory.CreateDirectory(t["hebe.v1.json.tmp"]);   // in the way
        var s = Open(t);
        s.Tick();
        Assert.False(s.SaveNow());
        Assert.Equal(Version1, File.ReadAllText(t["hebe.json"]));
        Directory.Delete(t["hebe.v1.json.tmp"]);
        Assert.True(s.SaveNow());
        Assert.Equal(Version1, File.ReadAllText(t["hebe.v1.json"]));
    }

    [Fact] // [EDGE-sources-3] [EDGE-sources-35]
    public void ExistingBackup_Kept_HalfOneReplaced()
    {
        using var t = new TempFolder();
        File.WriteAllText(t["hebe.json"], Version1);
        File.WriteAllText(t["hebe.v1.json"], "first");
        Open(t).Tick();
        Assert.Equal("first", File.ReadAllText(t["hebe.v1.json"]));
        Assert.Equal(2, OnDisk(t).Version);

        File.WriteAllText(t["hebe.json"], Version1);
        File.Delete(t["hebe.v1.json"]);
        File.WriteAllText(t["hebe.v1.json.tmp"], "half");
        Open(t).Tick();
        Assert.Equal(Version1, File.ReadAllText(t["hebe.v1.json"]));
        Assert.False(File.Exists(t["hebe.v1.json.tmp"]));
    }

    [Fact] // [EDGE-sources-4]
    public void SavedByOlderHebe_SitesWorkedOutAgain()
    {
        using var t = new TempFolder();
        File.WriteAllText(t["hebe.json"], Version1);
        var s = Open(t);
        s.Edit("lamp", "other.site").ConfirmedKey = "other.site/lamp";
        s.SaveNow();
        var old = Old.Configuration.Load(t["hebe.json"], ["solona.art"], _ => { });
        Assert.Equal((2, Old.UpdateMode.Never, "bb"), (old.Version, old.Mods["hash and key"].Choice, old.Mods["hash and key"].BaselineSha));
        Assert.True(old.Save(t["hebe.json"]));
        Assert.DoesNotContain("\"Source\"", File.ReadAllText(t["hebe.json"]));
        var c = Open(t).Current;
        Assert.Equal(("other.site", "solona.art", null), (c.Mods["lamp"].Source, c.Mods["hash"].Source, c.Mods["empty"].Source));
        Assert.Equal(10, c.Mods.Count);
    }

    [Theory] // [EDGE-sources-39]
    [InlineData("other.site/lamp", null, "other.site")]
    [InlineData(null, "other.site/lamp", "other.site")]
    [InlineData("a.site/x", "other.site/lamp", "a.site")]
    [InlineData("lamp", "lamp", "solona.art")]
    [InlineData("/lamp", null, "solona.art")]
    [InlineData("..\\x/lamp", null, "solona.art")]
    [InlineData("Not A Site/lamp", null, "solona.art")]
    public void KeyNamesTheSite(string? confirmed, string? baseline, string site)
    {
        using var t = new TempFolder();
        var c = new Configuration();
        c.Mods["m"] = new ModRecord { ConfirmedKey = confirmed, BaselineKey = baseline };
        c.Save(t["hebe.json"]);
        Assert.Equal(site, OnDisk(t).Mods["m"].Source);
    }

    [Fact] // [EDGE-sources-5]
    public void NewerFile_KeepsWhatItDoesntKnow()
    {
        using var t = new TempFolder();
        const string newer = """{"Version":7,"New":{"a":[1]},"Mods":{"m":{"Source":"solona.art","Later":"x"}},"Heliosphere":{"h":{"Moved":true,"Later":2,"Held":{"k":{"Pack":"p","Later":3}}}}}""";
        File.WriteAllText(t["hebe.json"], newer);
        var s = Open(t);
        s.Tick();
        Assert.Equal(newer, File.ReadAllText(t["hebe.json"]));   // nothing changed, nothing saved
        s.Edit("m").Refused = true;
        s.Tick();
        Assert.Equal(newer, File.ReadAllText(t["hebe.v7.json"]));
        var c = OnDisk(t);
        Assert.Equal(7, c.Version);
        Assert.Equal(1, c.Unknown!["New"].GetProperty("a")[0].GetInt32());
        Assert.Equal(("x", true), (c.Mods["m"].Unknown!["Later"].GetString(), c.Mods["m"].Refused));
        Assert.Equal((2, 3), (c.Heliosphere["h"].Unknown!["Later"].GetInt32(), c.Heliosphere["h"].Held["k"].Unknown!["Later"].GetInt32()));
    }

    [Fact] // [EDGE-sources-9]
    public void UnknownSite_KeptAndIgnored()
    {
        using var t = new TempFolder();
        File.WriteAllText(t["hebe.json"], """{"Version":2,"SourceModes":{"gone.site":"Automatic"},"Mods":{"m":{"Source":"gone.site","ConfirmedKey":"gone.site/m"}}}""");
        var s = Open(t);
        s.Edit("other");
        s.Tick();
        var c = OnDisk(t);
        Assert.Equal((UpdateMode.Automatic, "gone.site/m"), (c.SourceModes["gone.site"], c.Mods["m"].ConfirmedKey));
        Assert.False(File.Exists(t["hebe.v2.json"]));
    }

    [Fact] // [EDGE-sources-8]
    public void AnotherSite_KeepsOnlyWhatCountsEverywhere()
    {
        using var t = new TempFolder();
        File.WriteAllText(t["hebe.json"], """{"Version":2,"Mods":{"m":{"Source":"solona.art","Choice":"Never","BaselineSha":"a","BaselineKey":"b","InstalledSha":"c","ConfirmedKey":"d","AuthorAccepted":true,"Refused":true,"TriedSha":"e"}}}""");
        var s = Open(t);
        Assert.Equal("a", s.Edit("m", "solona.art").BaselineSha);
        var r = s.Edit("m", "other.site");
        Assert.Same(r, s.Mod("m"));
        Assert.Equal((UpdateMode.Never, "c", "other.site"), (r.Choice, r.InstalledSha, r.Source));
        Assert.Equal((null, null, null, null, false, false), (r.BaselineSha, r.BaselineKey, r.ConfirmedKey, r.TriedSha, r.AuthorAccepted, r.Refused));
    }
}

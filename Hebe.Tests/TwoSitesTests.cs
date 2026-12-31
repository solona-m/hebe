using Hebe.Core;
using Hebe.Settings;
using Hebe.Updates;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

/// <summary>solona.art together with a second site.</summary>
public partial class UpdaterTests
{
    private const string Other = "other.site", Lamp = "Lamp";
    private static PackBuilder LampPack(string version, string website = "https://other.site/mods/lamp") => new PackBuilder { Name = Lamp, Version = version, Website = website }.File("a.txt", version);

    private static Site Two(FakeSite other) => new() { MoreSites = [other] };
    private static string[] Statuses(Site s) => s.Updater.Settings.Status.Split('\n');

    [Fact] // [AC-sources-3]
    public void SecondSite_NotifiesThenUpdates_NamesItself()
    {
        var other = new FakeSite().Publish("lamp", LampPack("2.0"), picture: true);
        using var s = Two(other).Install(LampPack("1.0")).Begin().Run();
        Assert.Equal(["available Lamp"], s.Notices.Said);
        Assert.Equal((Other, true, "Hebe: 2.0 is available"), (s.View(Lamp)!.SourceName, s.View(Lamp)!.CanUpdate, s.View(Lamp)!.Text));
        Assert.Equal(0, other.Downloads);
        Assert.Equal(PictureTests.Jpeg(id: 9), File.ReadAllBytes(s.OpenPage(Lamp).Path!));
        other.Down = true;
        s.Updater.Update(Lamp);
        s.Run();
        Assert.Equal("Hebe: the update didn't work: other.site couldn't be reached.", s.View(Lamp)!.Text);
        other.Down = false;
        s.Updater.Update(Lamp);
        s.Run();
        Assert.Equal("2.0", s.VersionOf(Lamp));
        s.Updater.ChooseForSource(Other, UpdateMode.Automatic);
        other.Publish("lamp", LampPack("3.0"));
        s.Later(TimeSpan.FromHours(5));
        Assert.Equal("3.0", s.VersionOf(Lamp));
        Assert.Equal((Other, "other.site/lamp"), (s.Config.Mods[Lamp].Source, s.Config.Mods[Lamp].BaselineKey));
    }

    [Theory] // [AC-sources-2] [EDGE-sources-16]
    [InlineData(false, "other.site: other.site's list couldn't be read at ")]
    [InlineData(true, "other.site: Hebe needs an update to read other.site's list.")]
    public void OneDown_OtherUpdates(bool newerSchema, string status)
    {
        var other = new FakeSite { Down = !newerSchema, NewerSchema = newerSchema };
        using var s = Two(other).Publish("iris", V2()).Install(V1()).Begin().Run();
        Assert.Equal("2.0.0", s.VersionOf());
        Assert.StartsWith("solona.art: Last checked at ", Statuses(s)[0]);
        Assert.StartsWith(status, Statuses(s)[1]);
    }

    [Fact] // [AC-sources-5]
    public void RemovedFromItsSite_StopsThoughTheOtherSuggestsIt()
    {
        var other = new FakeSite().Publish("iris", V2(site: ""));
        using var s = Two(other).Publish("iris", V2()).Install(V1(site: "")).Begin().Run();
        s.Updater.Confirm(Iris, Other, "other.site/iris");
        s.NotNow = "you are in combat";
        s.Updater.Update(Iris);
        s.Run();
        Assert.Contains("waiting", s.View()!.Text);
        other.Mods.Clear();
        s.Later(TimeSpan.FromMinutes(2));
        s.Updater.CheckNow(Other); // solona.art's own check would stop it too
        s.Run();
        s.NotNow = null;
        s.Run(60);
        Assert.Equal("1.0.0", s.VersionOf());
        Assert.NotEmpty(s.View()!.Suggestions);
    }

    [Fact] // [AC-sources-2]
    public void SolonaArtDown_OtherUpdates()
    {
        var other = new FakeSite().Publish("lamp", LampPack("2.0"));
        using var s = Two(other).Install(LampPack("1.0"));
        s.FeedDown = true;
        s.Config.SourceModes[Other] = UpdateMode.Automatic;
        s.Begin().Run();
        Assert.Equal("2.0", s.VersionOf(Lamp));
        Assert.StartsWith("solona.art: solona.art's list couldn't be read at ", Statuses(s)[0]);
        Assert.StartsWith("other.site: Last checked at ", Statuses(s)[1]);
    }

    [Fact] // [AC-sources-2] [EDGE-sources-15]
    public void OneHangs_OtherChecks()
    {
        var gate = new TaskCompletionSource();
        var other = new FakeSite { Hangs = gate.Task };
        using var s = Two(other).Publish("iris", V2()).Install(V1()).Begin().Run();
        Assert.Equal("2.0.0", s.VersionOf());
        Assert.Equal("other.site: Checking…", Statuses(s)[1]);
        s.Later(TimeSpan.FromMinutes(2));
        Assert.True(s.Updater.Settings.CanCheck);   // solona.art can be asked again
        int before = s.Http.Requests.Count;
        s.Updater.CheckNow();
        s.Run(1);
        Assert.Equal((before + 1, 1), (s.Http.Requests.Count, other.Checks));
        gate.SetResult();
        Assert.True(SpinWait.SpinUntil(() => { s.Run(1); return Statuses(s)[1].StartsWith("other.site: Last checked at "); }, 10_000));
    }

    [Fact] // [AC-sources-2]
    public void FailedDownload_OtherSiteGoesOn()
    {
        var other = new FakeSite().Publish("lamp", LampPack("2.0"));
        using var s = Two(other).Publish("iris", V2()).Install(V1()).Install(LampPack("1.0"));
        s.Config.SourceModes[Other] = UpdateMode.Automatic;
        other.DuringDownload = () => other.Down = true;
        s.Begin().Run();
        Assert.Equal(("2.0.0", "1.0", 1), (s.VersionOf(), s.VersionOf(Lamp), other.Downloads));
        (other.DuringDownload, other.Down) = (null, false);
        s.Later(TimeSpan.FromHours(5));
        Assert.Equal("2.0", s.VersionOf(Lamp));
    }

    [Fact] // [AC-sources-3] [EDGE-sources-14]
    public void SameSlug_NothingShared()
    {
        var other = new FakeSite().Publish("iris", new PackBuilder { Name = "Other Iris", Version = "1.0", Website = "https://other.site/mods/iris" }, picture: true);
        using var s = Two(other).Publish("iris", V1()).Picture("iris", "0123abcd").Install(V1())
            .Install(new PackBuilder { Name = "Other Iris", Version = "1.0", Website = "https://other.site/mods/iris" }).Begin().Run();
        Assert.Equal(("iris", "other.site/iris"), (s.Config.Mods[Iris].BaselineKey, s.Config.Mods["Other Iris"].BaselineKey));
        Assert.NotEqual(s.OpenPage().Path, s.OpenPage("Other Iris").Path);
        Assert.Equal(PictureTests.Jpeg(), File.ReadAllBytes(s.OpenPage().Path!));
        s.Updater.Refuse(Iris, "solona.art");
        s.Run(1);
        Assert.True(s.View()!.CanAskAgain);
        Assert.True(s.View("Other Iris")!.CanReinstall);
    }

    [Fact] // [AC-sources-4]
    public void AsksOnce_RemembersAfterRestart()
    {
        var other = new FakeSite().Publish("iris", V2(site: "https://other.site/mods/iris"));
        using var s = Two(other).Publish("iris", V2()).Install(V1(site: "")).Begin().Run();
        Assert.Equal("Is this one of these mods?", s.View()!.Text);
        Assert.Equal(["Iris 2.0.0 (solona.art)", $"{Iris} 2.0.0 (other.site)"], s.View()!.Suggestions.Select(x => x.Text));
        Assert.Equal((0, 0), (s.Downloads, other.Downloads));
        s.Updater.Confirm(Iris, Other, "other.site/iris");
        s.Run().Restart().Run();
        Assert.Equal((Other, "other.site/iris"), (s.Config.Mods[Iris].Source, s.Config.Mods[Iris].ConfirmedKey));
        Assert.Equal((Other, "Hebe: 2.0.0 is available"), (s.View()!.SourceName, s.View()!.Text));
        s.Updater.Update(Iris);
        s.Run();
        Assert.Equal((0, 1), (s.Downloads, other.Downloads));
    }

    [Fact] // [EDGE-sources-41]
    public void NoToBoth_HoldsAtOnceAndLater()
    {
        var other = new FakeSite().Publish("iris", V2(site: "https://other.site/mods/iris"));
        using var s = Two(other).Publish("iris", V2()).Install(V1(site: "")).Begin().Run();
        s.Updater.Refuse(Iris, s.View()!.Source);
        s.Run(1);
        Assert.True(s.View()!.CanAskAgain);
        s.Restart().Run();
        Assert.True(s.View()!.CanAskAgain);
        Assert.Empty(s.Updater.Settings.Questions);
        s.Updater.AskAgain(Iris);
        s.Run(1);
        Assert.Equal(2, s.View()!.Suggestions.Count);
    }

    [Fact] // [EDGE-sources-8]
    public void NewLink_ForgetsTheOldSite()
    {
        var other = new FakeSite().Publish("iris", V2(site: "https://other.site/mods/iris"));
        using var s = Two(other).Publish("iris", V1()).Install(V1()).Begin().Run();
        s.Updater.Choose(Iris, UpdateMode.NotifyOnly);
        s.Updater.Refuse(Iris, "solona.art");
        s.Run(1);
        Directory.Delete(Path.Combine(s.Mods, Iris), true);
        V1(site: "https://other.site/mods/iris").Folder(Path.Combine(s.Mods, Iris));
        s.Updater.ModAdded(Iris);
        s.Run();
        Assert.Equal((Other, true, UpdateMode.NotifyOnly), (s.View()!.SourceName, s.View()!.CanUpdate, s.View()!.Choice));
        Assert.Equal((Other, false, UpdateMode.NotifyOnly), (s.Config.Mods[Iris].Source, s.Config.Mods[Iris].Refused, s.Config.Mods[Iris].Choice));
    }

    [Fact] // [EDGE-sources-42]
    public void SuggestionLeavesAnotherSitesRecord()
    {
        var other = new FakeSite { Down = true };
        using var s = Two(other).Publish("iris", V1()).Install(V1(site: ""));
        s.Config.Mods[Iris] = new ModRecord { Source = "gone.site", BaselineSha = "abc", BaselineKey = "gone.site/x" };
        s.Begin().Run();
        Assert.Equal(("gone.site", "abc"), (s.Config.Mods[Iris].Source, s.Config.Mods[Iris].BaselineSha));
    }

    [Fact] // [EDGE-sources-20]
    public void SamePackOtherSite_ReplacesTheJob()
    {
        var pack = V2(site: "");
        var other = new FakeSite().Publish("iris", pack);
        using var s = Two(other).Publish("iris", pack).Install(V1());
        s.NotNow = "you are in combat";
        s.Begin().Run();
        Assert.Equal((1, 0), (s.Downloads, other.Downloads));
        Directory.Delete(Path.Combine(s.Mods, Iris), true);
        V1(site: "https://other.site/mods/iris").Folder(Path.Combine(s.Mods, Iris));
        s.Updater.ModAdded(Iris);
        s.Updater.Choose(Iris, UpdateMode.Automatic);
        s.Run();
        Assert.Equal((1, 1), (s.Downloads, other.Downloads));
        s.NotNow = null;
        s.Run();
        Assert.Equal((Other, "other.site/iris"), (s.Config.Mods[Iris].Source, s.Config.Mods[Iris].BaselineKey));
    }

    [Fact] // [EDGE-sources-25] [EDGE-sources-47]
    public void SiteSetting_DropsOnlyItsJobs()
    {
        var other = new FakeSite().Publish("lamp", LampPack("2.0"));
        using var s = Two(other).Publish("iris", V2()).Install(V1()).Install(LampPack("1.0"));
        s.Config.SourceModes[Other] = UpdateMode.Automatic;
        s.NotNow = "you are in combat";
        s.Begin().Run();
        s.Updater.ChooseForSource(Other, UpdateMode.NotifyOnly);
        s.Run(1);
        s.NotNow = null;
        s.Run();
        Assert.Equal(("2.0.0", "1.0"), (s.VersionOf(), s.VersionOf(Lamp)));
        Assert.Equal(["available Lamp", "updated " + Iris], s.Notices.Said);
    }

    [Fact] // [EDGE-sources-47]
    public void CheckOfOneSite_StartsNothingFromTheOther()
    {
        var other = new FakeSite().Publish("lamp", LampPack("1.0"));
        using var s = Two(other).Publish("iris", V2()).Install(V1()).Install(LampPack("1.0"));
        s.Free = 0;
        s.Begin().Run();
        Assert.Equal(("1.0.0", 0), (s.VersionOf(), s.Downloads));   // waits for solona.art's next check
        s.Free = long.MaxValue;
        s.Later(TimeSpan.FromMinutes(2));
        s.Updater.CheckNow(Other);
        s.Run();
        Assert.Equal((2, 0), (other.Checks, s.Downloads));
        s.Later(TimeSpan.FromHours(4));
        Assert.Equal("2.0.0", s.VersionOf());
    }

    [Fact] // [EDGE-sources-26]
    public void MovesFromTwoSites_TwoNotices()
    {
        var other = new FakeSite(heliosphereAuthor: "lamp author").Publish("lamp", LampPack("2.0"));
        using var s = Two(other).Publish("iris", V2()).Install(Copy(), Hs)
            .Install(new PackBuilder { Version = "1.0" }.FromHeliosphere(Lamp, id: "22222222-2222-3333-4444-555555555555", authorId: "lamp author"), "hs-Lamp-1.0-def");
        s.Config.SourceModes[Other] = UpdateMode.Automatic;
        s.Begin().Run(60);
        Assert.Equal(["moved Iris", "moved to other.site Lamp"], s.Notices.Said);
        Assert.Equal(Other, s.Config.Mods["hs-Lamp-1.0-def"].Source);
    }

    [Fact] // [EDGE-sources-7]
    public void UnreadableSettings_EverySiteOnlyNotifies()
    {
        using var s = Two(new FakeSite());
        Directory.CreateDirectory(Path.GetDirectoryName(s.ConfigFile)!);
        File.WriteAllText(s.ConfigFile, "{ half a fi");
        s.Reload().Begin().Run();
        Assert.All(s.Updater.Settings.Sites, x => Assert.Equal(UpdateMode.NotifyOnly, x.Mode));
        Assert.Equal(2, s.Updater.Settings.Sites.Count);
    }

    [Fact] // [AC-sources-6]
    public void OneSite_SettingsLookAsBefore()
    {
        using var s = new Site().Begin().Run();
        var one = s.Updater.Settings;
        Assert.StartsWith("Last checked at ", one.Status);
        Assert.Equal(("solona.art", "Show pictures from solona.art", "Opening a mod's page asks solona.art for its picture, once for each picture."), (one.Sites.Single().Name, one.PicturesLabel, one.PicturesTip));
        using var t = Two(new FakeSite()).Begin().Run();
        Assert.Equal(("Show pictures from the mods' sites", "Opening a mod's page asks its site for its picture, once for each picture."), (t.Updater.Settings.PicturesLabel, t.Updater.Settings.PicturesTip));
    }
}

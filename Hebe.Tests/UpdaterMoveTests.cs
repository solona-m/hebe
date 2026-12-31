using System.Text.Json.Nodes;
using Hebe.Core;
using Hebe.Gui;
using Hebe.Settings;
using Hebe.Updates;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

/// <summary>Solona's mods from Heliosphere: when they move to solona.art, and when they stay.</summary>
public partial class UpdaterTests
{
    private const string Hs = "hs-Iris-1.0.0-abc";
    private const string Ready = "This mod is also on solona.art. Hebe can keep it up to date from there instead of Heliosphere.",
                         Before = "Hebe has moved this mod to solona.art before, so it leaves this copy with Heliosphere.",
                         DidntWork = "Hebe: the move to solona.art didn't work.", Kept = "Heliosphere keeps this mod up to date, as you chose.";

    private static PackBuilder Copy(string version = "1.0.0", string name = "Iris", string id = PackBuilder.IrisId, string? marker = null) =>
        new PackBuilder { Version = version }.Group("Size", "Single", 0, "Small", "Large").File("a.txt", "hs").FromHeliosphere(name, marker, id);

    /// <summary>The site's version without "Large".</summary>
    private static PackBuilder NoLarge(string version = "2.0.0") => new PackBuilder { Version = version }.Group("Size", "Single", 0, "Small", "Tiny").File("a.txt", "2");

    private static bool HasMarker(Site s, string folder = Hs) => File.Exists(Path.Combine(s.Mods, folder, "heliosphere.json"));
    private static void Large(Site s, string folder = Hs) => s.Sim.Choose(s.Sim.A, folder, true, 3, ("Size", ["Large"]));
    private static void Press(Site s, string folder = Hs) { Assert.True(s.View(folder)!.CanMove); s.Updater.Move(folder, s.View(folder)!.Missing); }

    [Theory] // [AC-helio-redirect-1]
    [InlineData(Hs, "2.0.0")]
    [InlineData(Hs, "1.0.0")]
    [InlineData("[HS] Iris (Default)", "1.0.0")]
    public void SolonasHeliosphereCopy_Moves_ThenUpdatesFromTheSite(string folder, string site)
    {
        var pack = V2();
        pack.Version = site;
        using var s = new Site().Publish("iris", pack).Install(Copy(), folder).Begin().Run();
        Assert.False(HasMarker(s, folder));
        Assert.Equal(site, s.VersionOf(folder));
        Assert.Equal($"Hebe: up to date ({site})", s.View(folder)!.Text);
        Assert.Equal(1, s.Downloads);
        var next = V2();
        next.Version = "3.0.0";
        s.Publish("iris", next).Later(TimeSpan.FromHours(5));
        Assert.Equal("3.0.0", s.VersionOf(folder));
        Assert.Equal(["moved Iris", "updated Iris - by Solona"], s.Notices.Said);
        Assert.Equal([folder], Directory.EnumerateFileSystemEntries(s.Mods).Select(Path.GetFileName));
    }

    [Fact] // [AC-helio-redirect-2]
    public void Move_KeepsSettingsAndPlace()
    {
        using var s = new Site();
        s.Sim.ImportFolder = "Dresses";
        s.Publish("iris", V2().Group("New", "Single", 1, "A", "B")).Install(Copy(), Hs);
        Large(s);
        s.Sim.Choose(s.Sim.B, Hs, false, 9, ("Size", ["Small"]));
        s.Begin().Run();
        Assert.Equal("on 3 Size=Large; New=B", s.Sim.Describe(s.Sim.A, Hs));
        Assert.Equal("off 9 Size=Small; New=B", s.Sim.Describe(s.Sim.B, Hs));
        Assert.Equal("Dresses/Iris - by Solona", s.Sim.ListPlace(Hs));
    }

    public static TheoryData<string> NotSolonas => ["other author", "other variant", "other mod", "other website", "no match", "author on the site", "hidden"];

    [Theory, MemberData(nameof(NotSolonas))] // [AC-helio-redirect-3] [EDGE-helio-redirect-2] [EDGE-helio-redirect-3]
    public void HeliospheresOtherMods_LeftAlone(string what)
    {
        using var s = new Site();
        var pack = what switch
        {
            "other author" => new PackBuilder().FromHeliosphere(authorId: "someone else"),
            "other variant" => new PackBuilder().FromHeliosphere(variant: "Bigger"),
            "no match" => new PackBuilder().FromHeliosphere("Rose"),
            _ => Copy(),
        };
        if (what == "other mod") pack.Name = "Plain Shirts";
        if (what == "other website") pack.Website = "https://example.com/";
        if (what == "author on the site") pack.Author = "Somebody Else";
        s.Publish("iris", V2()).Picture("iris", "0123abcd").Install(pack, Hs);
        if (what == "hidden") s.Feed["mods"]!.AsArray().Clear();
        s.Begin().Run();
        var files = Directory.GetFiles(Path.Combine(s.Mods, Hs)).ToDictionary(f => f, File.ReadAllText);
        s.Updater.Update(Hs);
        s.Updater.Move(Hs, []);
        s.Updater.Confirm(Hs, "solona.art", "iris");
        s.Run();
        Assert.Null(s.View(Hs));
        Assert.Equal(PictureKind.None, s.OpenPage(Hs).Kind);
        Assert.Equal((0, 0), (s.Downloads, s.ImagesAsked));
        Assert.Empty(s.Sim.Writes);
        Assert.Empty(s.Notices.Said);
        Assert.Equal(files, Directory.GetFiles(Path.Combine(s.Mods, Hs)).ToDictionary(f => f, File.ReadAllText));
    }

    [Theory] // [AC-helio-redirect-4] [EDGE-helio-redirect-4]
    [InlineData("2.1", "1.0")]
    [InlineData("1.0", "2.1")]
    public void HeliosphereAhead_Stays_UntilTheSiteCatchesUp(string marker, string meta)
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(meta, marker: marker), Hs).Begin().Run();
        Assert.True(HasMarker(s));
        Assert.Null(s.View(Hs));
        s.Updater.Move(Hs, []);
        s.Run();
        Assert.Equal(0, s.Downloads);
        var pack = V2();
        pack.Version = "2.1";
        s.Publish("iris", pack).Later(TimeSpan.FromHours(5));
        Assert.False(HasMarker(s));
    }

    [Fact] // [AC-helio-redirect-5]
    public void NotifyOnly_Copy_LineAndButton_NoNotice()
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs);
        s.Config.SourceModes["solona.art"] = UpdateMode.NotifyOnly;
        s.Begin().Run();
        Assert.Equal(Ready, s.View(Hs)!.Text);
        Assert.Equal(0, s.Downloads);
        Assert.Empty(s.Notices.Said);
        Press(s);
        s.Run();
        Assert.False(HasMarker(s));
        Assert.Equal(["moved Iris"], s.Notices.Said);
    }

    [Fact] // [AC-helio-redirect-6]
    public void Never_Copy_StaysWithHeliosphere_ChoiceShown()
    {
        using var s = new Site { NotNow = "in combat" }.Publish("iris", V2()).Install(Copy(), Hs).Begin().Run();
        s.Updater.Choose(Hs, UpdateMode.Never);
        s.NotNow = null;
        s.Run();
        Assert.True(HasMarker(s));
        Assert.Equal((Kept, true, UpdateMode.Never, false), (s.View(Hs)!.Text, s.View(Hs)!.HasChoice, s.View(Hs)!.Choice, s.View(Hs)!.CanMove));
        s.Updater.Move(Hs, []);
        s.Run();
        Assert.True(HasMarker(s));
        s.Updater.Choose(Hs, null);
        s.Run();
        Assert.False(HasMarker(s));
    }

    [Fact] // [AC-helio-redirect-6] [EDGE-helio-redirect-23]
    public void Never_SurvivesANewFolderName()
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs);
        s.Config.Heliosphere[PackBuilder.IrisId] = new() { Choice = UpdateMode.Never };
        Assert.True(s.Config.Save(s.ConfigFile));
        s.Begin().Run().Restart().Run();
        Directory.Delete(Path.Combine(s.Mods, Hs), true);
        s.Sim.Reload(Hs);
        s.Install(Copy("1.0.1"), "hs-Iris-1.0.1-def").Run();
        Assert.True(HasMarker(s, "hs-Iris-1.0.1-def"));
        Assert.Equal(Kept, s.View("hs-Iris-1.0.1-def")!.Text);
        Assert.Equal(0, s.Downloads);
    }

    [Fact] // [AC-helio-redirect-6]
    public void OlderFolderChoice_CountsUntilChanged()
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Iris);
        s.Config.Mods[Iris] = new() { Choice = UpdateMode.Never };
        s.Begin().Run();
        Assert.Equal(Kept, s.View(Iris)!.Text);
        s.Updater.Choose(Iris, UpdateMode.NotifyOnly);
        s.Run();
        Assert.Equal((null, UpdateMode.NotifyOnly), (s.Config.Mods[Iris].Choice, s.Config.Heliosphere[PackBuilder.IrisId].Choice));
        Press(s, Iris);
        s.Run();
        Assert.False(HasMarker(s, Iris));
        Assert.Equal(UpdateMode.NotifyOnly, s.View(Iris)!.Choice);   // the move takes the choice along

        using var t = new Site().Publish("iris", V2()).Install(Copy(), Iris);
        t.Config.Mods[Iris] = new() { Choice = UpdateMode.Never };
        t.Begin().Run();
        t.Updater.Choose(Iris, null);
        t.Run();
        Assert.False(HasMarker(t, Iris));
        Assert.Null(t.View(Iris)!.Choice);
    }

    [Fact] // [AC-helio-redirect-8]
    public void HeliospherePutsItBack_NotMovedAgain_ButtonDoes()
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs).Begin().Run();
        Assert.False(HasMarker(s));
        Copy().Folder(Path.Combine(s.Mods, Hs));
        s.Sim.Reload(Hs);
        s.Updater.ModAdded(Hs);
        s.Run().Later(TimeSpan.FromHours(5));
        Assert.True(HasMarker(s));
        Assert.Equal(Before, s.View(Hs)!.Text);
        s.Restart().Run();
        Assert.True(HasMarker(s));
        Assert.Equal((Before, 0), (s.View(Hs)!.Text, s.Downloads));
        Press(s);
        s.Run();
        Assert.False(HasMarker(s));
    }

    [Fact] // [EDGE-helio-redirect-12]
    public void CameBackInAnotherFolder_NotMoved()
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs).Begin().Run();
        s.Install(Copy("1.0.1"), "hs-Iris-1.0.1-def").Run();
        Assert.True(HasMarker(s, "hs-Iris-1.0.1-def"));
        Assert.Equal(Before, s.View("hs-Iris-1.0.1-def")!.Text);
        Assert.Equal(1, s.Downloads);
    }

    [Fact] // [EDGE-helio-redirect-13]
    public void TwoCopies_BothMoveInOneBatch()
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs).Install(Copy("0.9"), "hs-Iris-0.9-def").Begin().Run();
        Assert.False(HasMarker(s) || HasMarker(s, "hs-Iris-0.9-def"));
        Assert.Equal(["moved Iris,Iris"], s.Notices.Said);
    }

    [Fact] // [EDGE-helio-redirect-13]
    public void TwoCopies_RestartBetween_SecondOnlyGetsTheButton()
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs).Install(Copy("0.9"), "hs-Iris-0.9-def").Begin();
        for (int i = 0; i < 100 && HasMarker(s) && HasMarker(s, "hs-Iris-0.9-def"); i++) s.Run(0.25);
        s.Restart().Run();
        string left = HasMarker(s) ? Hs : "hs-Iris-0.9-def";
        Assert.Single(new[] { Hs, "hs-Iris-0.9-def" }, f => HasMarker(s, f));
        Assert.Equal(Before, s.View(left)!.Text);
        Press(s, left);
        s.Run();
        Assert.False(HasMarker(s, left));
    }

    [Fact] // [AC-helio-redirect-9] [AC-helio-redirect-7]
    public void ManyCopies_OneAtATime_SafeMoment_OneNotice()
    {
        using var s = new Site { NotNow = "in combat" };
        foreach (var (slug, name) in new[] { ("iris", "Iris"), ("rose", "Rose"), ("lily", "Lily") })
            s.Publish(slug, V2(name + " - by Solona", $"https://solona.art/mods/{slug}/")).Install(Copy(name: name, id: slug + "-id"), "hs-" + slug);
        s.Publish("aster", V2("Aster - by Solona", "https://solona.art/mods/aster/")).Install(V1("Aster - by Solona", "https://solona.art/mods/aster/"));
        s.Begin().Run();
        Assert.Equal(1, s.Downloads);   // the next waits until this one is in
        Assert.All(new[] { "hs-iris", "hs-rose", "hs-lily" }, f => Assert.True(HasMarker(s, f)));
        s.NotNow = null;
        s.Run(90);
        Assert.All(new[] { "hs-iris", "hs-rose", "hs-lily" }, f => Assert.False(HasMarker(s, f)));
        Assert.Equal(2, s.Notices.Said.Count);
        Assert.Equal("updated Aster - by Solona", s.Notices.Said[0]);
        Assert.Equal(["Iris", "Lily", "Rose"], s.Notices.Said[1]["moved ".Length..].Split(',').Order());
    }

    [Fact] // [AC-helio-redirect-11] [EDGE-helio-redirect-14]
    public void MissingOption_StaysAndIsNamed()
    {
        using var s = new Site().Publish("iris", NoLarge()).Install(Copy(), Hs);
        s.Sim.Choose(s.Sim.B, Hs, false, 0, ("Size", ["Large"]));   // only in a collection where it is off
        s.Begin().Run();
        Assert.True(HasMarker(s));
        Assert.Contains("doesn't have options you use: Size: Large.", s.View(Hs)!.Text);
        Assert.Equal([new LostChoice("Size", "Large")], s.View(Hs)!.Missing);
        Assert.Empty(s.Sim.Writes);
        Assert.Empty(s.Notices.Said);
        Press(s);   // seen, so it goes
        s.Run();
        Assert.False(HasMarker(s));
        Assert.Equal("off 0 Size=Small", s.Sim.Describe(s.Sim.B, Hs));
        Assert.Empty(s.Config.Heliosphere[PackBuilder.IrisId].Held);
    }

    [Fact] // [EDGE-sources-40]
    public void UnknownFieldsInALostChoice_ButtonStillMoves()
    {
        using var s = new Site().Publish("iris", NoLarge()).Install(Copy(), Hs);
        Large(s);
        s.Begin().Run();
        s.Updater.Dispose();
        string saved = File.ReadAllText(s.ConfigFile), newer = saved.Replace("\"Option\": \"Large\"", "\"Later\": 1, \"Option\": \"Large\"");
        Assert.NotEqual(saved, newer);
        File.WriteAllText(s.ConfigFile, newer);
        s.Restart().Run();
        Press(s);
        s.Run();
        Assert.False(HasMarker(s));
    }

    [Fact] // [EDGE-helio-redirect-19]
    public void UnchosenOptionMissing_StillMoves()
    {
        using var s = new Site().Publish("iris", NoLarge()).Install(Copy(), Hs);
        s.Sim.Choose(s.Sim.A, Hs, true, 0, ("Size", ["Small"]));
        s.Begin().Run();
        Assert.False(HasMarker(s));
    }

    public static TheoryData<string> OddNames => ["Large", "\U0001F469\u200D\U0001F680 L", new string('x', 140)];

    [Theory, MemberData(nameof(OddNames))] // [EDGE-helio-redirect-21]
    public void FirstPressShowsTheLoss_SecondMoves(string option)
    {
        var copy = new PackBuilder().Group("Size", "Single", 0, "Small", option, "Third").FromHeliosphere();
        using var s = new Site().Publish("iris", NoLarge()).Install(copy, Hs);
        s.Config.SourceModes["solona.art"] = UpdateMode.NotifyOnly;
        s.Sim.Choose(s.Sim.A, Hs, true, 0, ("Size", [option]));
        s.Begin().Run();
        Assert.Equal(Ready, s.View(Hs)!.Text);
        Press(s);
        s.Run();
        Assert.True(HasMarker(s));
        Assert.Equal([new LostChoice("Size", option)], s.View(Hs)!.Missing);
        s.Sim.Choose(s.Sim.A, Hs, true, 0, ("Size", ["Third"]));   // another choice than the one shown
        Press(s);
        s.Run();
        Assert.True(HasMarker(s));
        Assert.Equal([new LostChoice("Size", "Third")], s.View(Hs)!.Missing);
        s.Restart().Run();
        Press(s);
        s.Run();
        Assert.False(HasMarker(s));
    }

    [Fact] // [EDGE-helio-redirect-22]
    public void Format3Pack_MissingOption_Stays()
    {
        using var s = new Site().Publish("iris", NoLarge().Format3()).Install(Copy(), Hs);
        Large(s);
        s.Begin().Run();
        Assert.True(HasMarker(s));
        Assert.Equal([new LostChoice("Size", "Large")], s.View(Hs)!.Missing);
        s.Publish("iris", V2().Format3()).Later(TimeSpan.FromHours(5));
        Assert.False(HasMarker(s));
        Assert.Equal("on 3 Size=Large", s.Sim.Describe(s.Sim.A, Hs));
    }

    [Fact] // [EDGE-helio-redirect-27]
    public void UnreadableGroups_NoMove()
    {
        using var s = new Site().Publish("iris", new PackBuilder { Version = "2.0.0", FileVersion = 3 }.File("group_001_x.json", "{")).Install(Copy(), Hs).Begin().Run();
        Assert.True(HasMarker(s));
        Assert.Equal(DidntWork, s.View(Hs)!.Text);
        Press(s);
        s.Run();
        Assert.True(HasMarker(s));
        Assert.Equal(DidntWork, s.View(Hs)!.Text);
    }

    [Theory] // [EDGE-helio-redirect-17]
    [InlineData("", false)]
    [InlineData("https://solona.art/mods/rose/", false)]
    [InlineData("https://solona.art/mods/old-iris/", true)]
    public void PackOfAnotherEntry_NotMoved(string website, bool moves)
    {
        using var s = new Site().Publish("iris", V2(site: website)).Publish("rose", V2("Rose - by Solona", "https://solona.art/mods/rose/")).Install(Copy(), Hs);
        s.Feed["renames"]!["old-iris"] = "iris";
        s.Begin().Run();
        Assert.Equal(!moves, HasMarker(s));
        if (moves) return;
        Assert.Equal(DidntWork, s.View(Hs)!.Text);
        Assert.Empty(s.Sim.Writes);
    }

    [Fact] // [EDGE-helio-redirect-20]
    public void HeldPack_NotDownloadedAgain()
    {
        using var s = new Site().Publish("iris", NoLarge()).Install(Copy(), Hs).Install(Copy("0.9"), "hs-Iris-0.9-def");
        Large(s);
        Large(s, "hs-Iris-0.9-def");
        s.Begin().Run();
        Assert.Equal(2, s.Downloads);   // one for each copy
        s.Later(TimeSpan.FromHours(5)).Later(TimeSpan.FromDays(2));
        Assert.Equal(2, s.Downloads);
        s.Restart().Run();
        Assert.Equal(0, s.Downloads);
        Assert.Contains("Size: Large", s.View(Hs)!.Text);
        File.WriteAllText(Path.Combine(s.Mods, Hs, "heliosphere.json"), PackBuilder.Marker("Iris", "1.0.1"));
        s.Updater.ModAdded(Hs);
        s.Run();
        Assert.Equal(1, s.Downloads);   // Heliosphere changed this copy
        s.Publish("iris", V2()).Later(TimeSpan.FromHours(5));
        Assert.False(HasMarker(s) || HasMarker(s, "hs-Iris-0.9-def"));
    }

    [Theory] // [EDGE-helio-redirect-20]
    [InlineData("missing")]
    [InlineData("feature")]
    public void FileNotReadyYet_TriedAgainAfterADay(string what)
    {
        using var s = new Site();
        var pack = V2();
        if (what == "feature") { pack.RequiredFeatures = ["Later"]; s.Sim.Unsupported.Add("Later"); }
        s.Publish("iris", pack).Install(Copy(), Hs);
        var zip = s.Packs["iris"];
        if (what == "missing") s.Packs.Remove("iris");
        s.Begin().Run().Later(TimeSpan.FromHours(5));
        Assert.Equal(1, s.Downloads);
        Assert.StartsWith("Hebe: the update didn't work", s.View(Hs)!.Text);
        s.Packs["iris"] = zip;
        s.Sim.Unsupported.Clear();
        s.Later(TimeSpan.FromHours(25));
        Assert.False(HasMarker(s));
    }

    [Fact] // [EDGE-helio-redirect-10]
    public void RefusedMove_IsHeld_NotMoved()
    {
        var bad = V2();
        bad.Broken = true;
        using var s = new Site().Publish("iris", bad).Install(Copy(), Hs);
        Large(s);
        s.Begin().Run().Later(TimeSpan.FromDays(2));
        Assert.True(HasMarker(s));
        Assert.Equal("on 3 Size=Large", s.Sim.Describe(s.Sim.A, Hs));
        Assert.Equal((DidntWork, 1), (s.View(Hs)!.Text, s.Downloads));
        Assert.False(s.Config.Heliosphere[PackBuilder.IrisId].Moved);
        s.Restart().Run();
        Assert.Equal((DidntWork, true, 0), (s.View(Hs)!.Text, s.View(Hs)!.CanMove, s.Downloads));
        s.Publish("iris", V2());
        s.Later(TimeSpan.FromHours(5));
        Assert.False(HasMarker(s));
    }

    [Fact] // [EDGE-helio-redirect-6]
    public void HeliosphereUpdatesTheCopy_DuringDownload()
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs);
        s.DuringDownload = () => { s.DuringDownload = null; File.WriteAllText(Path.Combine(s.Mods, Hs, "heliosphere.json"), PackBuilder.Marker("Iris", "2.5")); };
        s.Begin().Run();
        Assert.True(HasMarker(s));
        Assert.Empty(s.Sim.Writes);
        Assert.Null(s.View(Hs));   // newer than the site's now
        Assert.Equal(1, s.Downloads);
    }

    /// <summary>Written just now, by the test's clock.</summary>
    private static void Touch(Site s, string folder = Hs) => File.SetLastWriteTimeUtc(Path.Combine(s.Mods, folder, "a.txt"), s.Now);

    [Fact] // [EDGE-helio-redirect-8]
    public void FolderJustChanged_SaysItWaits()
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs);
        Touch(s);
        s.Begin().Run();
        Assert.True(HasMarker(s));
        Assert.Equal(("Hebe: waiting: the mod's folder was just changed", false), (s.View(Hs)!.Text, s.View(Hs)!.CanMove));
        s.Run(120);
        Assert.False(HasMarker(s));
        Assert.Equal(1, s.Downloads);
    }

    [Fact] // [EDGE-helio-redirect-24]
    public void HsFolder_OrdinaryUpdate_WaitsForQuiet()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1(), Hs);
        Touch(s);
        s.Begin().Run();
        Assert.Equal("1.0.0", s.VersionOf(Hs));
        Assert.Equal(("Hebe: waiting: the mod's folder was just changed", false), (s.View(Hs)!.Text, s.View(Hs)!.CanUpdate));
        s.Run(120);
        Assert.Equal("2.0.0", s.VersionOf(Hs));
        Assert.Equal(["updated Iris - by Solona"], s.Notices.Said);
    }

    [Fact] // [EDGE-helio-redirect-25]
    public void NeverQuiet_OtherModsStillUpdate()
    {
        using var s = new Site().Publish("iris", V2()).Publish("rose", V2("Rose - by Solona", "https://solona.art/mods/rose/"))
                                .Install(Copy(), Hs).Install(V1("Rose - by Solona", "https://solona.art/mods/rose/"));
        s.Begin();
        for (int i = 0; i < 60; i++) { Touch(s); s.Updater.Move(Hs, []); s.Run(10); }
        Assert.True(HasMarker(s));
        Assert.Equal("2.0.0", s.VersionOf("Rose - by Solona"));
        Assert.Equal(["updated Rose - by Solona"], s.Notices.Said);
        Assert.InRange(s.Sim.PlacesAsked(Hs), 1, 14);   // looked at twice per wait, before and after the scan, however often the button is pressed
    }

    /// <summary>The pack is ready, and the scan of the folder is asked for but hasn't run.</summary>
    private static Site AtTheScan()
    {
        var s = new Site { NotNow = "you are in combat" }.Publish("iris", V2()).Install(Copy(), Hs).Begin().Run();
        s.Queue = [];
        s.Run(5);
        Assert.Empty(s.Queue);   // [EDGE-sources-49] nothing is read in combat
        s.NotNow = null;
        s.Run(5);
        Assert.Single(s.Queue);
        Assert.Equal((true, false), (HasMarker(s), s.Swap.Busy));
        return s;
    }

    private static void RunQueue(Site s) { var work = s.Queue!; s.Queue = null; foreach (var w in work) w().GetAwaiter().GetResult(); }

    [Theory] // [AC-sources-8] [EDGE-sources-48]
    [InlineData(1)]
    [InlineData(60)]
    public void FirstScan_InTheBackground_HoweverLong(int seconds)
    {
        using var s = AtTheScan();
        s.Now = s.Now.AddSeconds(seconds);
        RunQueue(s);
        s.Updater.Tick();
        Assert.False(HasMarker(s));   // in the frame that got the answer
        s.Run();
        Assert.Equal("2.0.0", s.VersionOf(Hs));
        Assert.Equal(["moved Iris"], s.Notices.Said);
    }

    [Fact] // [EDGE-sources-23]
    public void JobGoneDuringScan_Ignored()
    {
        using var s = AtTheScan();
        s.Updater.Choose(Hs, UpdateMode.Never);
        s.Run(1);
        RunQueue(s);
        s.Run();
        Assert.True(HasMarker(s));
        Assert.Equal(Kept, s.View(Hs)!.Text);
        Assert.Empty(s.Notices.Said);
    }

    [Fact] // [EDGE-sources-49]
    public void NoScanDuringAnotherSwap()
    {
        const string rose = "Rose - by Solona", link = "https://solona.art/mods/rose/";
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs).Install(V1(rose, link));
        Touch(s);
        s.Begin().Run(112);
        int asked = s.Sim.PlacesAsked(Hs);
        s.Publish("rose", V2(rose, link));
        s.Updater.CheckNow();
        for (int i = 0; i < 40; i++)
        {
            s.Run(0.25);
            if (s.Swap.Busy && s.Swap.Touching == null) Assert.Equal(asked, s.Sim.PlacesAsked(Hs));
        }
        Assert.True(s.Swap.Busy);   // past the two minutes, the other mod's swap still under way
        Assert.True(HasMarker(s));
        s.Run(60);
        Assert.False(HasMarker(s));
    }

    [Fact] // [EDGE-helio-redirect-15]
    public void SiteCopyInstalledToo_BothStay()
    {
        using var s = new Site().Publish("iris", V2()).Install(V2()).Install(Copy(), Hs).Begin().Run();
        Assert.False(HasMarker(s));
        Assert.Equal((Iris, Iris + " (2)"), (s.Sim.ListPlace(Iris), s.Sim.ListPlace(Hs)));
        Assert.Equal(1, s.Downloads);
    }

    [Fact] // [EDGE-helio-redirect-16]
    public void UnreadableConfig_MovesNothing()
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs);
        Directory.CreateDirectory(Path.GetDirectoryName(s.ConfigFile)!);
        File.WriteAllText(s.ConfigFile, "{ broken");
        s.Reload();
        s.Begin().Run();
        Assert.True(HasMarker(s));
        Assert.Equal((Ready, 0), (s.View(Hs)!.Text, s.Downloads));
    }

    [Fact] // [EDGE-helio-redirect-16]
    public void OddConfig_LoadsWithoutTheOddParts()
    {
        using var t = new TempFolder();
        File.WriteAllText(t["hebe.json"], """{"Heliosphere":{"a":null,"b":{"Moved":true,"Held":null},"c":{"Held":{"x":null,"y":{"Pack":"p","Missing":null},"z":{"Missing":[null,{"Option":"o"},{"Group":"g"}]}}}}}""");
        var c = Configuration.Parse(File.ReadAllBytes(t["hebe.json"]));
        Assert.Equal(["b", "c"], c.Heliosphere.Keys.Order());
        Assert.True(c.Heliosphere["b"].Moved);
        Assert.Empty(c.Heliosphere["c"].Held["y"].Missing);
        Assert.Equal([new LostChoice("g", null)], c.Heliosphere["c"].Held["z"].Missing);
        File.WriteAllText(t["hebe.json"], """{"Heliosphere":null}""");
        Assert.Empty(Configuration.Parse(File.ReadAllBytes(t["hebe.json"])).Heliosphere);
    }

    [Theory] // [EDGE-helio-redirect-18]
    [InlineData(UpdateMode.Never)]
    [InlineData(UpdateMode.NotifyOnly)]
    public void ChoiceChangedWhileWaiting_DropsTheMove(UpdateMode mode)
    {
        using var s = new Site { NotNow = "in combat" }.Publish("iris", V2()).Install(Copy(), Hs).Begin().Run();
        s.Updater.Choose(Hs, mode);
        s.NotNow = null;
        s.Run();
        Assert.True(HasMarker(s));
        Assert.Equal(1, s.Downloads);
    }

    [Theory] // [EDGE-helio-redirect-18] [AC-helio-redirect-6]
    [InlineData(UpdateMode.Never)]
    [InlineData(UpdateMode.NotifyOnly)]
    public void ChoiceForOneFolder_CountsForTheOther(UpdateMode mode)
    {
        const string second = "hs-Iris-0.9-def";
        using var s = new Site { NotNow = "in combat" }.Publish("iris", V2()).Install(Copy(), Hs).Install(Copy("0.9"), second);
        s.Config.Mods[second] = new() { Choice = UpdateMode.Automatic };
        s.Begin().Run();
        s.Updater.Choose(Hs, mode);
        s.NotNow = null;
        s.Run(60);
        Assert.True(HasMarker(s) && HasMarker(s, second));
        Assert.Equal((mode, mode), (s.View(Hs)!.Choice, s.View(second)!.Choice));
        s.Updater.Choose(second, null);
        s.Run(60);
        Assert.False(HasMarker(s) || HasMarker(s, second));
    }

    [Fact] // [EDGE-helio-redirect-6]
    public void NotOursAgainAndAgain_DownloadsOncePerCheck()
    {
        // meta.json is locked whenever Hebe looks closely, while the scan goes by what it read before
        using var s = new Site().Publish("iris", V2()).Install(V1(), Hs);
        FileStream? hold = null;
        s.DuringDownload = () => hold ??= new FileStream(Path.Combine(s.Mods, Hs, "meta.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        s.Begin().Run(120);
        Assert.Equal(1, s.Downloads);
        hold!.Dispose();
        s.Later(TimeSpan.FromHours(5));
        Assert.Equal("2.0.0", s.VersionOf(Hs));
    }

    [Theory] // [AC-helio-redirect-3]
    [InlineData(true)]
    [InlineData(false)]
    public void LinkedFolder_NeverOffered(bool copy)
    {
        using var s = new Site().Publish("iris", V2());
        (copy ? Copy() : V1()).Folder(s.Temp["elsewhere"]);
        string link = Path.Combine(s.Mods, Hs);
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{s.Temp["elsewhere"]}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!) p.WaitForExit();
        s.Sim.Add(Hs);
        s.Begin().Run(60);
        Assert.Equal(0, s.Downloads);
        Assert.Null(s.View(Hs));
        Directory.Delete(link);
    }

    [Fact] // [AC-helio-redirect-8] [EDGE-helio-redirect-11]
    public void PutBackDuringTheMove_NotTriedAgain()
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs);
        // Heliosphere answers the mod's disappearance at once
        s.Sim.Deleted += f => { if (f == Hs) Copy().Folder(Path.Combine(s.Mods, Hs)); };
        s.Begin().Run(60).Later(TimeSpan.FromHours(5));
        Assert.True(HasMarker(s));
        Assert.Equal((Before, 1), (s.View(Hs)!.Text, s.Downloads));
        Assert.Empty(s.Notices.Said);
        Assert.Equal([Hs], Directory.EnumerateFileSystemEntries(s.Mods).Select(Path.GetFileName));
    }

    [Fact] // [EDGE-helio-redirect-26]
    public void AbandonedAfterSwapped_CountsAsMoved()
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs).Begin();
        for (int i = 0; i < 200 && HasMarker(s); i++) s.Run(0.25);
        // the game closed before the move was written down, and Heliosphere put its copy back
        string journal = s.Temp[@"config\journal.json"];
        var written = File.ReadAllBytes(journal);
        s.Updater.Dispose();
        s.Config.Heliosphere.Clear();
        s.Config.Save(s.ConfigFile);
        File.WriteAllBytes(journal, written);
        Copy().Folder(Path.Combine(s.Mods, Hs));
        s.Sim = s.Sim.Restart();
        s.Reload();
        s.Http.Requests.Clear();
        s.Begin().Run();
        Assert.True(HasMarker(s));
        Assert.Equal((Before, 0), (s.View(Hs)!.Text, s.Downloads));
    }

    [Fact] // [AC-helio-redirect-7]
    public void MoveFinishedAfterARestart_NamedByItsPack()
    {
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs).Begin();
        string journal = s.Temp[@"config\journal.json"];
        for (int i = 0; i < 200 && HasMarker(s); i++) s.Run(0.25);
        var written = File.ReadAllBytes(journal);
        s.Updater.Dispose();
        s.Notices.Said.Clear();
        File.WriteAllBytes(journal, written);
        s.Sim = s.Sim.Restart();
        s.Reload();
        s.Begin().Run();
        Assert.Equal(["moved Iris - by Solona"], s.Notices.Said);
    }

    [Fact] // [EDGE-helio-redirect-29]
    public void AskBeforeMove_ButtonOnly()
    {
        void Flag(Site s) => s.Feed["mods"]![0]!["askBeforeMove"] = true;
        using var s = new Site().Publish("iris", V2()).Install(Copy(), Hs);
        Flag(s);
        s.Begin().Run();
        Assert.Equal((Ready, 0), (s.View(Hs)!.Text, s.Downloads));
        Press(s);
        s.Run();
        Assert.False(HasMarker(s));

        using var waiting = new Site { NotNow = "in combat" }.Publish("iris", V2()).Install(Copy(), Hs).Begin().Run();
        Flag(waiting);
        waiting.Later(TimeSpan.FromHours(5));
        waiting.NotNow = null;
        waiting.Run();
        Assert.True(HasMarker(waiting));

        using var ordinary = new Site().Publish("iris", V2()).Install(V1());
        Flag(ordinary);
        ordinary.Begin().Run();
        Assert.Equal("2.0.0", ordinary.VersionOf());
    }
}

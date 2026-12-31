using System.Diagnostics;
using Hebe.Core;
using Hebe.Updates;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

public partial class ModSwapTests
{
    private const string Folder = "Iris - by Solona";

    /// <summary>One mod folder, one Penumbra, one Hebe.</summary>
    private sealed class World : IDisposable
    {
        public readonly TempFolder Temp = new();
        public PenumbraSim Sim;
        public readonly Workspace Space;
        public readonly SwapJournal Journal;
        public ModSwap Swap;
        public DateTime Now = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public readonly List<string> Said = [];
        public string? StopAt;
        public int Sleeps;
        public string FolderName = Folder;

        public World(string folder = Folder, Action<PenumbraSim>? before = null)
        {
            FolderName = folder;
            Directory.CreateDirectory(Temp["mods"]);
            Space = new Workspace(Temp["mods"]);
            Journal = new SwapJournal(Temp[@"config\journal.json"]);
            Sim = new PenumbraSim(Temp["mods"]);
            Old().Folder(Space.Mod(folder));
            before?.Invoke(Sim);
            Sim.Add(folder);
            Sim.Choose(Sim.A, folder, true, 7, ("Size", ["Large"]), ("Parts", ["Belt"]));
            Swap = Make();
        }

        public static PackBuilder Old() => new PackBuilder { Version = "1.0.0" }.Group("Size", "Single", 0, "Small", "Large").Group("Gone", "Single", 0, "X", "Y")
                                                                                .Group("Parts", "Multi", 0, "Bow", "Belt").File("old.txt", "old");
        public static PackBuilder New() => new PackBuilder { Version = "2.0.0" }.Group("Parts", "Multi", 0, "Belt", "Hat", "Bow").Group("Size", "Single", 0, "Tiny", "Small", "Large").File("new.txt", "new");

        public ModSwap Make()
        {
            var s = new ModSwap(Sim, FakeSite.Managers, Journal, () => Now, _ => { }, _ => Sleeps++, at => { if (at == StopAt) { StopAt = null; throw new SwapStopped(); } });
            s.Installed += r => Said.Add("installed " + r.FeedSha);
            s.Undone += (f, why) => Said.Add("undone");
            s.Stuck += (f, why) => Said.Add("stuck");
            return s;
        }

        public SwapStart Start(PackBuilder? pack = null)
        {
            pack ??= New();
            Space.Create();
            pack.Folder(Space.New(FolderName));
            return Swap.Start(Space, FolderName, PackMeta.OfFolder(Space.New(FolderName))!, PackBuilder.Offer("sha"), scan: FolderScan.Of(Space.Mod(FolderName), () => Now));
        }

        public void Run(int seconds = 30) { for (int i = 0; i < seconds * 4 && Swap.Busy; i++) { Swap.Tick(); Now = Now.AddMilliseconds(250); } }

        /// <summary>The game closes and starts again.</summary>
        public void Restart()
        {
            Sim = Sim.Restart();
            Said.Clear();
            Swap = Make();
            Assert.True(Swap.Recover());
            Run();
            Space.Clean(true);
        }

        public bool IsOld => File.Exists(Path.Combine(Space.Mod(FolderName), "old.txt")) && !File.Exists(Path.Combine(Space.Mod(FolderName), "new.txt"));
        public bool IsNew => File.Exists(Path.Combine(Space.Mod(FolderName), "new.txt")) && !File.Exists(Path.Combine(Space.Mod(FolderName), "old.txt"));
        public string Settings => Sim.Describe(Sim.A, FolderName);
        public const string OldSettings = "on 7 Size=Large; Gone=X; Parts=Belt";
        public const string NewSettings = "on 7 Parts=Belt; Size=Large";

        public void AssertOld() { Assert.True(IsOld); Assert.Equal(OldSettings, Settings); Assert.Equal("none", Sim.Describe(Sim.B, FolderName)); Assert.Contains(FolderName, Sim.A.Cache); }
        public void AssertNew() { Assert.True(IsNew); Assert.Equal(NewSettings, Settings); Assert.Equal("none", Sim.Describe(Sim.B, FolderName)); Assert.Contains(FolderName, Sim.A.Cache); }

        public void Dispose() { Sim.LetGo(); Temp.Dispose(); }
    }

    private static void DeleteFolder(string path) => Directory.Delete(path, true);

    [Fact]
    public void Sim_PlainReload_WithFewerGroups_Throws()
    {
        using var w = new World();
        DeleteFolder(w.Space.Mod(Folder));
        World.New().Folder(w.Space.Mod(Folder));
        Assert.Throws<ArgumentOutOfRangeException>(() => w.Sim.Reload(Folder));
        Assert.DoesNotContain(Folder, w.Sim.A.Cache);   // enabled, and without effect
    }

    [Fact] // [EDGE-hebe-core-37] [EDGE-hebe-core-27] [AC-hebe-core-4]
    public void FewerOrNoGroups_ModStaysInEffect()
    {
        using var w = new World();
        Assert.IsType<SwapStart.Started>(w.Start());
        w.Run();
        w.AssertNew();
        Assert.Equal(["installed sha"], w.Said);
        using var none = new World();
        none.Start(new PackBuilder { Version = "3" }.File("new.txt", ""));
        none.Run();
        Assert.Equal("on 7 ", none.Settings);
        Assert.Contains(Folder, none.Sim.A.Cache);
    }

    [Fact] // [AC-hebe-core-5]
    public void Update_FolderIsThePack_NoBackupLeft()
    {
        using var w = new World();
        File.WriteAllText(Path.Combine(w.Space.Mod(Folder), "mine.txt"), "added by the player");
        w.Start();
        w.Run();
        w.Space.Clean(false);
        w.Space.RemoveIfEmpty();
        Assert.Equal(["meta.json", "new.txt"], Directory.EnumerateFiles(w.Space.Mod(Folder)).Select(Path.GetFileName).Order());
        Assert.Equal([Folder], Directory.EnumerateFileSystemEntries(w.Space.ModRoot).Select(Path.GetFileName));
        Assert.False(w.Journal.Exists);
    }

    public static TheoryData<string> Steps => ["journal written", "old set aside", "dropped", "new in place", "added", "swapped", "restored", "reported", "old in trash", "journal gone"];

    [Theory, MemberData(nameof(Steps))] // [AC-hebe-core-6] [EDGE-hebe-core-22] [EDGE-hebe-core-23] [EDGE-hebe-core-47]
    public void StoppedAtEveryStep_WholeOldOrWholeNew_WithSettings(string step)
    {
        using var w = new World();
        w.StopAt = step;
        Assert.Throws<SwapStopped>(() => { w.Start(); w.Run(); });
        w.Restart();
        if (step is "journal written" or "old set aside" or "dropped" or "new in place" or "added") w.AssertOld(); else w.AssertNew();
        Assert.False(w.Swap.Busy);
        w.Space.RemoveIfEmpty();
        Assert.Equal([Folder], Directory.EnumerateFileSystemEntries(w.Space.ModRoot).Select(Path.GetFileName));
    }

    [Theory] // [AC-hebe-core-6]
    [InlineData("new taken out")]
    [InlineData("old back")]
    public void StoppedWhilePuttingBack_OldReturns(string step)
    {
        using var w = new World();
        w.StopAt = step;
        Assert.Throws<SwapStopped>(() => StartBroken(w));
        w.Restart();
        w.AssertOld();
    }

    /// <summary>A pack Hebe finds fine and Penumbra won't load.</summary>
    private static SwapStart StartBroken(World w)
    {
        var pack = World.New();
        pack.Broken = true;
        return w.Start(pack);
    }

    [Fact] // [EDGE-hebe-core-24]
    public void UnloadablePack_RolledBack_WithOptionsAndPlace()
    {
        using var w = new World(before: s => s.ImportFolder = "New");
        w.Sim.SetListPlace(Folder, "Dresses/My Iris");
        StartBroken(w);
        w.Run();
        w.AssertOld();
        Assert.Equal("Dresses/My Iris", w.Sim.ListPlace(Folder));
        Assert.Equal(["undone"], w.Said);
        Assert.False(w.Swap.Busy);
    }

    [Theory] // [EDGE-hebe-core-44]
    [InlineData("Reload")]
    [InlineData("Add")]
    public void ThrowFromPenumbra_RollsBack(string call)
    {
        using var w = new World();
        w.Sim.Throws.Add(call);
        w.Start();
        Assert.True(w.IsOld);
        w.Sim.Throws.Clear();
        w.Run();
        w.AssertOld();
        Assert.Equal(["undone"], w.Said);
    }

    [Fact] // [EDGE-hebe-core-53]
    public void HandleHeldAfterAddMod_RollbackSucceedsLater()
    {
        using var w = new World();
        w.Sim.HoldAfterAdd = true;
        StartBroken(w);
        w.Run(5);
        Assert.True(w.Swap.Busy);
        Assert.Equal(["stuck"], w.Said);
        w.Sim.HoldAfterAdd = false;
        w.Sim.LetGo();
        w.Run();
        w.AssertOld();
    }

    [Fact] // [EDGE-hebe-core-39]
    public void SecondRenameFails_OldBackSameTick()
    {
        using var w = new World();
        w.Space.Create();
        World.New().Folder(w.Space.New(Folder));
        var meta = PackMeta.OfFolder(w.Space.New(Folder))!;
        using (File.OpenRead(Path.Combine(w.Space.New(Folder), "new.txt")))
            Assert.IsType<SwapStart.Started>(w.Swap.Start(w.Space, Folder, meta, PackBuilder.Offer("sha")));
        Assert.True(w.IsOld);   // without a single Tick
        Assert.Equal(2, w.Sleeps);
        w.Run();
        w.AssertOld();
    }

    [Fact] // [EDGE-hebe-core-39]
    public void BothFail_JournalKept_OneTryASecond_NoSleep()
    {
        using var w = new World();
        w.Sim.HoldAfterAdd = true;
        StartBroken(w);
        int sleeps = w.Sleeps;
        w.Run(20);
        Assert.Equal(sleeps, w.Sleeps);
        Assert.True(w.Journal.Exists);
        Assert.Single(w.Said);   // told once
        Assert.True(Directory.Exists(w.Space.Old(Folder)));
    }

    [Fact] // [EDGE-hebe-core-21]
    public void OpenFile_ChangesNothing()
    {
        using var w = new World();
        using (File.OpenRead(Path.Combine(w.Space.Mod(Folder), "old.txt"))) Assert.IsType<SwapStart.InUse>(w.Start());
        w.AssertOld();
        Assert.False(w.Swap.Busy);
        Assert.Empty(w.Sim.Writes);
        Assert.DoesNotContain("deleted " + Folder, w.Sim.Events);
    }

    [Fact] // [EDGE-hebe-core-28]
    public void JunctionFolder_NeverSwapped()
    {
        using var w = new World();
        Directory.Move(w.Space.Mod(Folder), w.Temp["elsewhere"]);
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{w.Space.Mod(Folder)}\" \"{w.Temp["elsewhere"]}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!) p.WaitForExit();
        Assert.IsType<SwapStart.NotOurs>(w.Start());
        Assert.True(File.Exists(Path.Combine(w.Temp["elsewhere"], "old.txt")));
        Directory.Delete(w.Space.Mod(Folder));
    }

    [Fact] // [EDGE-hebe-core-48] [AC-hebe-core-14]
    public void HeliosphereTakesOver_AtTheRename()
    {
        using var w = new World();
        var swap = new ModSwap(w.Sim, FakeSite.Managers, w.Journal, () => w.Now, _ => { }, _ => { }, at =>
        {
            if (at == "old set aside") File.WriteAllText(Path.Combine(w.Space.Old(Folder), "heliosphere.json"), "{}");
        });
        w.Space.Create();
        World.New().Folder(w.Space.New(Folder));
        Assert.IsType<SwapStart.NotOurs>(swap.Start(w.Space, Folder, PackMeta.OfFolder(w.Space.New(Folder))!, PackBuilder.Offer("sha")));
        Assert.True(w.IsOld);
        Assert.False(swap.Busy);
        Assert.Empty(w.Sim.Writes);
        Assert.DoesNotContain("deleted " + Folder, w.Sim.Events);
        Assert.IsType<SwapStart.NotOurs>(w.Start());   // and from then on at the first look
    }

    [Theory] // [EDGE-hebe-core-46]
    [InlineData("Dresses/Iris - by Solona", "Iris - by Solona", "", "Dresses/Iris - by Solona")]
    [InlineData("Dresses/Mine", "Iris II", "", "Dresses/Mine")]
    [InlineData("Dresses/Iris - by Solona", "Iris II", "", "Dresses/Iris II")]
    [InlineData("Iris - by Solona", "Iris II", "", "Iris II")]
    [InlineData("A/Iris - by Solona (2)", "Iris - by Solona", "A/Iris - by Solona", "A/Iris - by Solona (2)")]
    [InlineData("A/Iris - by Solona", "Iris II", "A/Iris II", "A/Iris II (2)")]
    [InlineData("A/Iris - by Solona", "Iris II", "A/Iris II|A/Iris II (2)", "A/Iris II (3)")]
    [InlineData("A/Iris - by Solona", "Iris / Rose", "", "A/Iris \\ Rose")]
    public void ListPlace_Restored(string place, string newName, string taken, string expected)
    {
        using var w = new World(before: s =>
        {
            s.ImportFolder = "Imported";
            foreach (var (t, i) in taken.Split('|', StringSplitOptions.RemoveEmptyEntries).Select((t, i) => (t, i)))
            {
                new PackBuilder { Name = "Other " + i }.Folder(Path.Combine(s.Root, "other" + i));
                s.Add("other" + i);
                s.SetListPlace("other" + i, t);
            }
        });
        w.Sim.SetListPlace(Folder, place);
        var pack = World.New();
        pack.Name = newName;
        w.Start(pack);
        w.Run();
        Assert.Equal(expected, w.Sim.ListPlace(Folder));
        Assert.Equal(["installed sha"], w.Said);
    }

    [Fact] // [EDGE-hebe-core-46]
    public void ListPlace_EveryNameTaken_StillUpdates()
    {
        using var w = new World(before: s =>
        {
            for (int i = 1; i <= 20; i++)
            {
                new PackBuilder { Name = "Other " + i }.Folder(Path.Combine(s.Root, "other" + i));
                s.Add("other" + i);
                s.SetListPlace("other" + i, i == 1 ? "A/Iris II" : $"A/Iris II ({i})");
            }
        });
        w.Sim.SetListPlace(Folder, "A/Iris - by Solona");
        var pack = World.New();
        pack.Name = "Iris II";
        w.Start(pack);
        w.Run();
        w.AssertNew();
        Assert.Equal(["installed sha"], w.Said);
    }

    [Fact] // [EDGE-hebe-core-50]
    public void CrashWhileDeletingOld_NewStays_NothingRestoredFromTrash()
    {
        using var w = new World();
        w.StopAt = "old in trash";
        Assert.Throws<SwapStopped>(() => { w.Start(); w.Run(); });
        var trash = Directory.EnumerateDirectories(Path.Combine(w.Space.ModRoot, ".hebe", "trash")).Single();
        File.Delete(Path.Combine(trash, "old.txt"));   // half deleted
        w.Restart();
        w.AssertNew();
    }

    [Fact] // [EDGE-hebe-core-51]
    public void SwappedNotWritten_OldKeptWhole_HashNotMoved()
    {
        using var w = new World();
        FileStream? hold = null;
        var swap = new ModSwap(w.Sim, FakeSite.Managers, w.Journal, () => w.Now, _ => { }, _ => { }, at => { if (at == "added") hold = File.OpenRead(w.Temp[@"config\journal.json"]); });
        swap.Installed += _ => w.Said.Add("installed");
        swap.Stuck += (_, why) => w.Said.Add("stuck " + why);
        w.Swap = swap;
        w.Start();
        w.Run(20);
        w.AssertNew();
        Assert.Equal(["stuck Disk"], w.Said);
        Assert.True(File.Exists(Path.Combine(w.Space.Old(Folder), "old.txt")));
        hold!.Dispose();
        w.Restart();
        w.AssertOld();   // the disk still said the old one
    }

    [Fact] // [EDGE-hebe-core-52]
    public void ModDeletedAfterSwapped_NotBroughtBack()
    {
        using var w = new World();
        w.StopAt = "swapped";
        Assert.Throws<SwapStopped>(() => w.Start());
        DeleteFolder(w.Space.Mod(Folder));
        w.Restart();
        Assert.False(Directory.Exists(w.Space.Mod(Folder)));
        Assert.False(w.Swap.Busy);
        Assert.Empty(w.Space.SetAside());
    }

    [Fact] // [EDGE-hebe-core-54]
    public void NextSwap_WaitsForPreviousJournal()
    {
        using var w = new World();
        w.Start();
        Assert.IsType<SwapStart.Wait>(w.Start());
        w.Run(5);
        Assert.IsType<SwapStart.Wait>(w.Start());
        w.Run();
        Assert.IsType<SwapStart.Started>(w.Start());
    }

    [Fact] // [EDGE-hebe-core-55]
    public void FolderName_PassedExactly_SettingsFound()
    {
        using var w = new World("IRIS - By solona");
        w.Start();
        w.Run();
        w.AssertNew();
    }

    [Fact] // [EDGE-hebe-core-42]
    public void UnreadableJournal_ModWhole()
    {
        using var w = new World();
        w.StopAt = "old set aside";
        Assert.Throws<SwapStopped>(() => w.Start());
        File.WriteAllText(w.Temp[@"config\journal.json"], "{\"ModRoot\":");
        w.Restart();
        w.AssertOld();   // also listed again: Penumbra started while the folder was away
        Assert.False(w.Journal.Exists);
    }

    [Theory]
    [InlineData(@"..\..\evil")]
    [InlineData(@"a\b")]
    [InlineData("C:")]
    public void JournalPaths_LeadNowhereElse(string folder)
    {
        using var w = new World();
        w.Journal.Save(new SwapRecord(w.Space.ModRoot, folder, SwapStage.Swapping, "", "", "", "", true, []));
        Assert.Equal((JournalState.Damaged, null), w.Journal.Load());
    }

    [Fact] // [EDGE-hebe-core-31]
    public void NoUsablePenumbra_StillPutsFolderBack()
    {
        using var w = new World();
        w.StopAt = "dropped";
        Assert.Throws<SwapStopped>(() => w.Start());
        w.Sim = w.Sim.Restart();
        w.Sim.Usable = false;
        w.Swap = w.Make();
        Assert.True(w.Swap.Recover());
        Assert.True(w.IsOld);
        w.Run(20);
        Assert.True(w.Journal.Exists);   // settings still to come
        w.Sim.Usable = true;
        w.Run();
        w.AssertOld();
    }

    [Fact]
    public void MarkerAppearedWhileClosed_OnlyLeftoversGo()
    {
        using var w = new World();
        w.StopAt = "added";
        Assert.Throws<SwapStopped>(() => w.Start());
        File.WriteAllText(Path.Combine(w.Space.Mod(Folder), "heliosphere.json"), "{}");
        w.Restart();
        Assert.True(w.IsNew);
        Assert.Empty(w.Sim.Writes);
        Assert.Empty(w.Space.SetAside());
    }

    private static void Until(World w, string step) { w.StopAt = step; Assert.Throws<SwapStopped>(() => { w.Start(); w.Run(); }); }

    [Fact]
    public void JournalInUseAtTheEnd_DeletedLater()
    {
        using var w = new World();
        w.Start();
        w.Run(5);
        using (File.OpenRead(w.Temp[@"config\journal.json"])) { w.Run(30); Assert.True(w.Swap.Busy); }
        w.Run();
        Assert.False(w.Journal.Exists);
        Assert.False(w.Swap.Busy);
    }

    [Fact]
    public void JournalInUseAtStart_WaitsAndKeepsTheSettings()
    {
        using var w = new World();
        Until(w, "swapped");
        w.Sim = w.Sim.Restart();
        w.Swap = w.Make();
        using (new FileStream(w.Temp[@"config\journal.json"], FileMode.Open, FileAccess.Read, FileShare.None)) Assert.False(w.Swap.Recover());
        Assert.True(w.Swap.Recover());
        w.Run();
        w.AssertNew();
    }

    [Fact] // [EDGE-hebe-core-42]
    public void NoJournal_OldInUse_ComesBackLater()
    {
        using var w = new World();
        Until(w, "old set aside");
        w.Journal.Delete();
        w.Sim = w.Sim.Restart();
        w.Swap = w.Make();
        using (File.OpenRead(Path.Combine(w.Space.Old(Folder), "old.txt")))
        {
            Assert.True(w.Swap.Recover());
            w.Run(5);
            Assert.False(Directory.Exists(w.Space.Mod(Folder)));
        }
        w.Run();
        w.AssertOld();
    }

    [Fact] // [EDGE-hebe-core-52]
    public void ModDeletedAfterSwapped_OldInUse_StillNotBroughtBack()
    {
        using var w = new World();
        Until(w, "swapped");
        DeleteFolder(w.Space.Mod(Folder));
        using (File.OpenRead(Path.Combine(w.Space.Old(Folder), "old.txt")))
        {
            w.Sim = w.Sim.Restart();
            w.Swap = w.Make();
            Assert.True(w.Swap.Recover());
            w.Run(5);
            Assert.True(w.Journal.Exists);   // it is what says "don't put it back"
        }
        w.Restart();
        Assert.False(Directory.Exists(w.Space.Mod(Folder)));
        Assert.Empty(w.Space.SetAside());
    }

    [Fact]
    public void DriveMissingAtStart_Waits_UnlessPenumbraMovedOn()
    {
        using var w = new World();
        Until(w, "swapped");
        w.Sim = w.Sim.Restart();
        Directory.Move(w.Space.ModRoot, w.Temp["away"]);
        w.Swap = w.Make();
        Assert.False(w.Swap.Recover());
        Assert.True(w.Journal.Exists);
        Directory.Move(w.Temp["away"], w.Space.ModRoot);
        Assert.True(w.Swap.Recover());
        w.Run();
        w.AssertNew();

        using var other = new World();
        Until(other, "swapped");
        Directory.Move(other.Space.ModRoot, other.Temp["away"]);
        Directory.CreateDirectory(other.Temp["elsewhere"]);
        other.Sim.Root = other.Temp["elsewhere"];
        other.Swap = other.Make();
        Assert.True(other.Swap.Recover());
        Assert.False(other.Swap.Busy);
    }

    [Theory]
    [InlineData("OwnSettings")]
    [InlineData("Collections")]
    [InlineData("SetOptions")]
    [InlineData("SetEnabled")]
    [InlineData("ModRoot")]
    public void OneFailedAnswer_SettingsComeBackLater(string call)
    {
        using var w = new World();
        w.StopAt = "swapped";
        Assert.Throws<SwapStopped>(() => w.Start());
        w.Sim = w.Sim.Restart();
        if (call == "SetEnabled") w.Sim.SetEnabled(w.Sim.A.Id, Folder, false);
        w.Sim.Throws.Add(call);
        w.Swap = w.Make();
        w.Swap.Recover();
        w.Run(5);
        w.Sim.Throws.Clear();
        w.Run();
        w.AssertNew();
        Assert.False(w.Swap.Busy);
    }

    [Fact]
    public void PenumbraTurnedOffWhileRestoring_SettingsComeBackLater()
    {
        using var w = new World();
        w.StopAt = "swapped";
        Assert.Throws<SwapStopped>(() => w.Start());
        w.Sim = w.Sim.Restart();
        w.Sim.Throws.Add("OwnSettings");
        w.Swap = w.Make();
        w.Swap.Recover();
        w.Run(3);
        w.Sim.Usable = false;
        w.Run(100);
        Assert.True(w.Journal.Exists);
        w.Sim.Throws.Clear();
        w.Sim.Usable = true;
        w.Run();
        w.AssertNew();
    }

    [Fact]
    public void MetaInUseAfterTheSwap_OptionsComeBackLater()
    {
        using var w = new World();
        FileStream? hold = null;
        w.Swap = new ModSwap(w.Sim, FakeSite.Managers, w.Journal, () => w.Now, _ => { }, _ => { }, at =>
        {
            if (at == "added") hold = new FileStream(Path.Combine(w.Space.Mod(Folder), "meta.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        });
        w.Start();
        w.Run(5);
        Assert.True(w.IsNew);   // no needless way back
        hold!.Dispose();
        w.Run();
        w.AssertNew();
    }

    [Fact]
    public void OldInUseForLong_ThePlayersLaterChoicesStay()
    {
        using var w = new World();
        FileStream? hold = null;
        w.Swap = new ModSwap(w.Sim, FakeSite.Managers, w.Journal, () => w.Now, _ => { }, _ => { }, at => { if (at == "swapped") hold = File.OpenRead(Path.Combine(w.Space.Old(Folder), "old.txt")); });
        w.Start();
        w.Run(30);
        w.Sim.Choose(w.Sim.A, Folder, false, 1, ("Size", ["Tiny"]));
        hold!.Dispose();
        w.Restart();
        Assert.Equal("off 1 Parts=Belt; Size=Tiny", w.Settings);
        Assert.Empty(w.Space.SetAside());
    }

    [Fact]
    public void TurnedOffRightAfter_LaterChoicesStay()
    {
        using var w = new World();
        w.Start();
        w.Run(3);
        w.Swap.Close();
        Assert.False(w.Journal.Exists);
    }

    [Fact] // [AC-hebe-core-14]
    public void HeliosphereTakesOver_WhilePuttingBack()
    {
        using var w = new World();
        w.Sim.HoldAfterAdd = true;
        StartBroken(w);
        w.Run(3);
        File.WriteAllText(Path.Combine(w.Space.Mod(Folder), "heliosphere.json"), "{}");
        w.Sim.LetGo();
        w.Sim.Writes.Clear();
        w.Run();
        Assert.True(File.Exists(Path.Combine(w.Space.Mod(Folder), "heliosphere.json")));
        Assert.Empty(w.Sim.Writes);
        Assert.False(w.Swap.Busy);
    }

    [Fact] // [AC-hebe-core-14]
    public void HeliosphereTakesOver_AtTheRename_MoveBackRefused_StaysListed()
    {
        using var w = new World();
        FileStream? hold = null;
        w.Swap = new ModSwap(w.Sim, FakeSite.Managers, w.Journal, () => w.Now, _ => { }, _ => { }, at =>
        {
            if (at != "old set aside") return;
            File.WriteAllText(Path.Combine(w.Space.Old(Folder), "heliosphere.json"), "{}");
            hold = File.OpenRead(Path.Combine(w.Space.Old(Folder), "old.txt"));
        });
        Assert.IsType<SwapStart.NotOurs>(w.Start());
        w.Run(3);
        hold!.Dispose();
        w.Run();
        Assert.True(w.IsOld);
        Assert.True(w.Sim.Mods().ContainsKey(Folder));
        Assert.Empty(w.Sim.Writes);
        Assert.False(w.Swap.Busy);
    }

    [Theory]
    [InlineData("pack", UpdateProblem.PenumbraRefused)]
    [InlineData("Add", UpdateProblem.PenumbraSilent)]
    [InlineData("Reload", UpdateProblem.PenumbraSilent)]
    [InlineData("in use", UpdateProblem.FolderInUse)]
    public void Undone_SaysWhy(string wrong, UpdateProblem why)
    {
        using var w = new World();
        var said = new List<UpdateProblem>();
        FileStream? hold = null;
        w.Swap = new ModSwap(w.Sim, FakeSite.Managers, w.Journal, () => w.Now, _ => { }, _ => { }, at =>
        {
            if (wrong == "in use" && at == "dropped") hold = File.OpenRead(Path.Combine(w.Space.New(Folder), "new.txt"));
        });
        w.Swap.Undone += (_, p) => said.Add(p);
        if (wrong is "Add" or "Reload") w.Sim.Throws.Add(wrong);
        if (wrong == "pack") StartBroken(w); else w.Start();
        hold?.Dispose();
        w.Run(2);
        w.Sim.Throws.Clear();
        w.Run();
        Assert.Equal([why], said);
        w.AssertOld();
        Assert.Equal(why == UpdateProblem.PenumbraRefused, UpdateProblems.IsAboutTheFile(why));
    }

    [Fact]
    public void FolderNameWithASpaceInFront_ComesBackAfterACrash()
    {
        using var w = new World(" Iris");
        Until(w, "old set aside");
        w.Restart();
        w.AssertOld();
        using var none = new World(" Iris");
        Until(none, "old set aside");
        none.Journal.Delete();
        none.Restart();
        none.AssertOld();
    }

    [Fact]
    public void RetryingOneCollection_LeavesThePlayersChoicesInTheOther()
    {
        using var w = new World();
        w.Sim.Choose(w.Sim.B, Folder, true, 2, ("Size", ["Large"]));
        w.Sim.FailFor = w.Sim.B.Id;
        w.Start();
        w.Run(3);
        w.Sim.Choose(w.Sim.A, Folder, false, 1, ("Size", ["Tiny"]));
        w.Sim.FailFor = null;
        w.Run();
        Assert.Equal("off 1 Parts=Belt; Size=Tiny", w.Settings);
        Assert.StartsWith("on 2 ", w.Sim.Describe(w.Sim.B, Folder));
        Assert.EndsWith("Size=Large", w.Sim.Describe(w.Sim.B, Folder));
    }

    [Fact]
    public void JournalLockedForLong_SaysSo_AndGoesWhenHebeIsTurnedOff()
    {
        using var w = new World();
        w.Start();
        using (File.OpenRead(w.Temp[@"config\journal.json"]))
        {
            w.Run(60);
            Assert.Contains("stuck", w.Said);
        }
        w.Swap.Close();
        Assert.False(w.Journal.Exists);
    }

    [Theory] // [AC-hebe-core-4] [EDGE-hebe-core-46]
    [InlineData("ListPlace")]
    [InlineData("SetListPlace")]
    [InlineData("Collections")]
    public void ListPlace_ComesBackAfterAFailedAnswer(string call)
    {
        using var w = new World();
        w.Sim.SetListPlace(Folder, "Dresses/Iris - by Solona");
        w.StopAt = "added";
        Assert.Throws<SwapStopped>(() => w.Start());
        w.StopAt = null;
        w.Journal.Save(w.Journal.Load().Record! with { Stage = SwapStage.Swapped });
        w.Sim.SetListPlace(Folder, "elsewhere");
        w.Sim.Throws.Add(call);
        w.Swap = w.Make();
        w.Swap.Recover();
        w.Run(5);
        w.Sim.Throws.Clear();
        w.Run();
        Assert.Equal("Dresses/Iris - by Solona", w.Sim.ListPlace(Folder));
        w.AssertNew();
        Assert.False(w.Swap.Busy);
    }

    [Fact]
    public void JournalLockedAtStart_SaysSoOnce()
    {
        using var w = new World();
        Until(w, "swapped");
        w.Said.Clear();
        w.Swap = w.Make();
        using (new FileStream(w.Temp[@"config\journal.json"], FileMode.Open, FileAccess.Read, FileShare.None))
            for (int i = 0; i < 60; i++) Assert.False(w.Swap.Recover());
        Assert.Equal(["stuck"], w.Said);
    }

    [Theory]
    [InlineData(".HEBE")]
    [InlineData("..")]
    [InlineData("a\\b")]
    [InlineData("C:x")]
    [InlineData("x.")]
    [InlineData("")]
    public void FolderNames_ThatLeadElsewhere(string name) => Assert.False(PackPaths.IsFolderIn(@"C:\mods", name));

    [Fact] // [EDGE-hebe-core-42]
    public void JournalWithAnImpossiblePath_IsDamaged()
    {
        using var w = new World();
        Until(w, "swapped");
        w.Journal.Save(w.Journal.Load().Record! with { ModRoot = "C:\\mods\0" });
        Assert.Equal(JournalState.Damaged, w.Journal.Load().State);
    }

    [Fact] // [AC-sources-9] [EDGE-sources-6]
    public void JournalFrom2612_32_Finishes()
    {
        using var w = new World();
        SwapRecord? done = null;
        Until(w, "swapped");
        string root = System.Text.Json.JsonSerializer.Serialize(w.Space.ModRoot), a = w.Sim.A.Id.ToString();
        File.WriteAllText(w.Temp[@"config\journal.json"], $$$"""
            {"ModRoot":{{{root}}},"Folder":"{{{Folder}}}","Stage":1,"FeedSha":"sha","OldName":"Iris","NewVersion":"2.0.0","ListPath":"","ListNameIsDefault":true,
             "Collections":[{"Id":"{{{a}}}","Settings":{"Enabled":true,"Priority":7,"Options":{"Size":["Large"],"Gone":["X"],"Parts":["Belt"] } } }],"Restored":false,"HeliosphereId":null,"MarkerSha":null}
            """);
        w.Sim = w.Sim.Restart();
        w.Swap = w.Make();
        w.Swap.Installed += r => done = r;
        Assert.True(w.Swap.Recover());
        w.Run();
        w.AssertNew();
        Assert.Equal(("sha", null, null), (done!.FeedSha, done.Source, done.Key));   // the updater takes that for the first site
    }
}

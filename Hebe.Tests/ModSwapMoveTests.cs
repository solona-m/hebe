using Hebe.Core;
using Hebe.Updates;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

/// <summary>Taking one of Solona's mods over from Heliosphere: the same swap, with the copy's own marker in play.</summary>
public partial class ModSwapTests
{
    private const string Hs = "hs-Iris-1.0.0-abc";

    private sealed class CopyWorld : IDisposable
    {
        public readonly TempFolder Temp = new();
        public PenumbraSim Sim;
        public readonly Workspace Space;
        public readonly SwapJournal Journal;
        public ModSwap Swap;
        public DateTime Now = new(2037, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public readonly List<string> Said = [];
        public Action<string>? At;
        public string? StopAt;

        public CopyWorld()
        {
            Directory.CreateDirectory(Temp["mods"]);
            Space = new Workspace(Temp["mods"]);
            Journal = new SwapJournal(Temp[@"config\journal.json"]);
            Sim = new PenumbraSim(Temp["mods"]) { ImportFolder = "Dresses" };
            Old().Folder(Space.Mod(Hs));
            Sim.Add(Hs);
            Sim.Choose(Sim.A, Hs, true, 7, ("Size", ["Large"]), ("Parts", ["Belt"]));
            Age(Space.Mod(Hs));
            Swap = Make();
        }

        public static PackBuilder Old() => World.Old().FromHeliosphere();

        /// <summary>Written long ago, by the test's clock.</summary>
        public void Age(string path)
        {
            foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(f, Now.AddDays(-1));
            foreach (var d in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories).Append(path)) Directory.SetLastWriteTimeUtc(d, Now.AddDays(-1));
        }

        public ModSwap Make()
        {
            var s = new ModSwap(Sim, FakeSite.Managers, Journal, () => Now, _ => { }, _ => { }, at => { At?.Invoke(at); if (at == StopAt) { StopAt = null; throw new SwapStopped(); } });
            s.Installed += r => Said.Add($"installed {r.FeedSha} {r.HeliosphereId}");
            s.Undone += (_, why) => Said.Add("undone " + why);
            s.Abandoned += r => Said.Add($"abandoned {r.Stage} {r.HeliosphereId}");
            return s;
        }

        public SwapStart Start(PackBuilder? pack = null, params LostChoice[] agreed) => Start(new Move(FakeSite.Managers.OwnCopy(Space.Mod(Hs))!, [], agreed), pack);

        /// <summary>The scan to start with; a fresh one unless the test sets it.</summary>
        public Func<FolderScan?>? Scan;

        public SwapStart Start(Move move, PackBuilder? pack = null)
        {
            pack ??= World.New();
            Space.Create();
            Space.ToTrash(Space.New(Hs));
            pack.Folder(Space.New(Hs));
            return Swap.Start(Space, Hs, PackMeta.OfFolder(Space.New(Hs))!, PackBuilder.Offer("sha"), move with { Groups = ModGroups.OfPack(Space.New(Hs))! },
                              Scan == null ? FolderScan.Of(Space.Mod(Hs), () => Now) : Scan());
        }

        public void Run(int seconds = 30) { for (int i = 0; i < seconds * 4 && Swap.Busy; i++) { Swap.Tick(); Now = Now.AddMilliseconds(250); } }

        public void Restart()
        {
            Sim = Sim.Restart();
            Said.Clear();
            At = null;
            Swap = Make();
            Assert.True(Swap.Recover());
            Run();
            Space.Clean(true);
        }

        public string In(string name) => Path.Combine(Space.Mod(Hs), name);
        public bool IsCopy => File.Exists(In("old.txt")) && File.Exists(In("heliosphere.json")) && !File.Exists(In("new.txt"));
        public bool IsNew => File.Exists(In("new.txt")) && !File.Exists(In("heliosphere.json")) && !File.Exists(In("old.txt"));

        public void AssertCopy()
        {
            Assert.True(IsCopy);
            Assert.Equal("on 7 Size=Large; Gone=X; Parts=Belt", Sim.Describe(Sim.A, Hs));
            Assert.Equal("none", Sim.Describe(Sim.B, Hs));
            Assert.Equal("Dresses/[HS] Iris (Default)", Sim.ListPlace(Hs));
            Assert.Contains(Hs, Sim.A.Cache);
        }

        public void AssertNew()
        {
            Assert.True(IsNew);
            Assert.Equal("on 7 Parts=Belt; Size=Large", Sim.Describe(Sim.A, Hs));
            Assert.Equal("Dresses/Iris - by Solona", Sim.ListPlace(Hs));
            Assert.Contains(Hs, Sim.A.Cache);
        }

        public void Dispose() { Sim.LetGo(); Temp.Dispose(); }
    }

    /// <summary>The old version's "Gone" group isn't in the new one: the player was told.</summary>
    private static readonly LostChoice Gone = new("Gone", "X");

    [Theory, MemberData(nameof(Steps))] // [AC-helio-redirect-10] [EDGE-helio-redirect-9]
    public void Move_StoppedAtEveryStep_WholeOldOrWholeNew(string step)
    {
        using var w = new CopyWorld { StopAt = step };
        Assert.Throws<SwapStopped>(() => { w.Start(null, Gone); w.Run(); });
        w.Restart();
        if (step is "journal written" or "old set aside" or "dropped" or "new in place" or "added") w.AssertCopy(); else w.AssertNew();
        Assert.False(w.Swap.Busy);
        w.Space.RemoveIfEmpty();
        Assert.Equal([Hs], Directory.EnumerateFileSystemEntries(w.Space.ModRoot).Select(Path.GetFileName));
    }

    [Theory] // [AC-helio-redirect-10] [EDGE-helio-redirect-9]
    [InlineData("new taken out")]
    [InlineData("old back")]
    public void Move_StoppedWhilePuttingBack_CopyReturns(string step)
    {
        using var w = new CopyWorld { StopAt = step };
        var broken = World.New();
        broken.Broken = true;
        Assert.Throws<SwapStopped>(() => { w.Start(broken, Gone); w.Run(); });
        w.Restart();
        w.AssertCopy();
    }

    [Fact] // [EDGE-helio-redirect-10]
    public void Move_Refused_CopyBackWithSettingsAndPlace()
    {
        using var w = new CopyWorld();
        var broken = World.New();
        broken.Broken = true;
        Assert.IsType<SwapStart.Started>(w.Start(broken, Gone));
        w.Run();
        w.AssertCopy();
        Assert.Equal(["undone PenumbraRefused"], w.Said);
        Assert.False(w.Swap.Busy);
    }

    [Fact] // [AC-helio-redirect-11] [EDGE-helio-redirect-14]
    public void LosesChoice_WritesNothing()
    {
        using var w = new CopyWorld();
        w.Sim.Choose(w.Sim.B, Hs, false, 0, ("Gone", ["Y"]));   // off, and still the player's
        Assert.Equal([Gone, new LostChoice("Gone", "Y")], Assert.IsType<SwapStart.LosesChoice>(w.Start(null, Gone)).Missing);
        Assert.True(w.IsCopy);
        Assert.False(w.Journal.Exists);
        Assert.False(w.Swap.Busy);
        Assert.Empty(w.Sim.Writes);
        Assert.Equal(["added " + Hs], w.Sim.Events);
        Assert.IsType<SwapStart.Started>(w.Start(null, Gone, new LostChoice("Gone", "Y")));
    }

    [Theory] // [EDGE-helio-redirect-6] [EDGE-helio-redirect-7]
    [InlineData(true)]
    [InlineData(false)]
    public void Move_MarkerChangedAtTheRename_PutBack(bool before)
    {
        using var w = new CopyWorld();
        var move = new Move(FakeSite.Managers.OwnCopy(w.Space.Mod(Hs))!, [], [Gone]);
        void Change(string folder) => File.WriteAllText(Path.Combine(folder, "heliosphere.json"), PackBuilder.Marker("Iris", "1.0.1"));
        if (before) Change(w.Space.Mod(Hs));
        else w.At = at => { if (at == "old set aside") Change(w.Space.Old(Hs)); };
        w.Sim.Events.Clear();
        Assert.IsType<SwapStart.NotOurs>(w.Start(move));
        w.AssertCopy();
        Assert.False(w.Swap.Busy);
        Assert.Empty(w.Sim.Events);
        Assert.Empty(w.Sim.Writes);
    }

    [Theory] // [EDGE-helio-redirect-8]
    [InlineData("file")]
    [InlineData("folder")]
    [InlineData("rename")]
    public void Move_WaitsForAQuietFolder(string what)
    {
        using var w = new CopyWorld();
        Directory.CreateDirectory(w.In("sub"));
        w.Age(w.Space.Mod(Hs));
        var written = w.Now.AddSeconds(-30);
        if (what == "file") File.SetLastWriteTimeUtc(w.In("old.txt"), written);
        if (what == "folder") Directory.SetLastWriteTimeUtc(w.In("sub"), written);
        if (what == "rename") w.At = at => { if (at == "old set aside") File.SetLastWriteTimeUtc(Path.Combine(w.Space.Old(Hs), "old.txt"), written); };
        w.Sim.Events.Clear();
        var until = Assert.IsType<SwapStart.NotQuiet>(w.Start(null, Gone)).Until;
        Assert.Equal(written + ModSwap.Quiet, until);
        w.AssertCopy();
        Assert.False(w.Swap.Busy);
        Assert.Empty(w.Sim.Events);
        w.At = null;
        w.Now = until;
        Assert.IsType<SwapStart.Started>(w.Start(null, Gone));
    }

    [Fact] // [EDGE-sources-22]
    public void OldScan_NotAccepted()
    {
        using var w = new CopyWorld();
        w.Scan = () => null;
        Assert.IsType<SwapStart.ScanFirst>(w.Start(null, Gone));
        var seen = FolderScan.Of(w.Space.Mod(Hs), () => w.Now);
        w.Scan = () => seen;
        w.Now = w.Now.AddSeconds(5.1);
        Assert.IsType<SwapStart.ScanFirst>(w.Start(null, Gone));
        w.AssertCopy();
        Assert.False(w.Swap.Busy);
        Assert.Empty(w.Sim.Writes);
        w.Now = w.Now.AddSeconds(-0.2);
        Assert.IsType<SwapStart.Started>(w.Start(null, Gone));
    }

    [Fact] // [EDGE-sources-22]
    public void WrittenAfterTheScan_PutBack()
    {
        using var w = new CopyWorld();
        var seen = FolderScan.Of(w.Space.Mod(Hs), () => w.Now);
        w.Scan = () => seen;
        var written = w.Now.AddSeconds(-1);
        File.SetLastWriteTimeUtc(w.In("old.txt"), written);
        w.Sim.Events.Clear();
        Assert.Equal(written + ModSwap.Quiet, Assert.IsType<SwapStart.NotQuiet>(w.Start(null, Gone)).Until);
        w.AssertCopy();
        Assert.False(w.Swap.Busy);
        Assert.Empty(w.Sim.Events);
    }

    [Fact] // [EDGE-helio-redirect-8]
    public void Move_DateInTheFuture_DoesntBlock()
    {
        using var w = new CopyWorld();
        File.SetLastWriteTimeUtc(w.In("old.txt"), w.Now.AddYears(3));
        Assert.IsType<SwapStart.Started>(w.Start(null, Gone));
    }

    [Theory] // [EDGE-helio-redirect-11]
    [InlineData(true)]
    [InlineData(false)]
    public void Move_HeliosphereTakesOver_WhilePuttingBack(bool same)
    {
        using var w = new CopyWorld();
        var marker = File.ReadAllBytes(w.In("heliosphere.json"));
        w.Sim.HoldAfterAdd = true;
        var broken = World.New();
        broken.Broken = true;
        w.Start(broken, Gone);
        w.Run(3);
        if (same) File.WriteAllBytes(w.In("heliosphere.json"), marker); else File.WriteAllText(w.In("heliosphere.json"), "{}");
        w.Sim.LetGo();
        w.Run();
        Assert.True(File.Exists(w.In("heliosphere.json")));
        Assert.False(File.Exists(w.In("old.txt")));
        Assert.Equal([$"abandoned Swapping {PackBuilder.IrisId}"], w.Said);
        Assert.Empty(w.Space.SetAside());
        Assert.False(w.Swap.Busy);
    }

    [Theory] // [AC-helio-redirect-10] [EDGE-helio-redirect-11] [EDGE-helio-redirect-26]
    [InlineData("old set aside", "Swapping")]
    [InlineData("dropped", "Swapping")]
    [InlineData("swapped", "Swapped")]
    [InlineData("restored", "Swapped")]
    public void Move_IdenticalMarkerInPlace_ItsCopyStays(string step, string stage)
    {
        using var w = new CopyWorld { StopAt = step };
        Assert.Throws<SwapStopped>(() => { w.Start(null, Gone); w.Run(); });
        // Heliosphere puts its copy back while the game is closed: the very same files, and one more to know it by
        w.Space.ToTrash(w.Space.Mod(Hs));
        CopyWorld.Old().File("theirs.txt", "").Folder(w.Space.Mod(Hs));
        w.Restart();
        Assert.True(File.Exists(w.In("theirs.txt")));
        Assert.True(w.IsCopy);
        Assert.Equal([$"abandoned {stage} {PackBuilder.IrisId}"], w.Said);
        Assert.Empty(w.Space.SetAside());
        Assert.False(w.Swap.Busy);
        Assert.True(w.Sim.Mods().ContainsKey(Hs));
    }

    [Fact] // [EDGE-helio-redirect-16]
    public void OldJournal_StillRecovers()
    {
        using var w = new World();
        w.StopAt = "dropped";
        Assert.Throws<SwapStopped>(() => w.Start());
        string file = w.Temp[@"config\journal.json"], text = File.ReadAllText(file);
        var json = System.Text.Json.Nodes.JsonNode.Parse(text)!.AsObject();
        json.Remove("HeliosphereId");
        json.Remove("MarkerSha");
        File.WriteAllText(file, json.ToJsonString());
        w.Restart();
        w.AssertOld();
    }
}

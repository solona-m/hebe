using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Hebe.Core;
using Hebe.Gui;
using Hebe.Settings;
using Hebe.Sources;
using Hebe.Updates;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

/// <summary>End to end: the real updater, source, files and zips, with a pretend solona.art, Penumbra and clock.</summary>
public partial class UpdaterTests
{
    private const string Iris = "Iris - by Solona";

    private sealed class Notices : INotices
    {
        public readonly List<string> Said = [];
        public void Updated(IReadOnlyList<(string Folder, string Name)> mods) => Said.Add("updated " + string.Join(",", mods.Select(m => m.Name)));
        public void Moved(string site, IReadOnlyList<(string Folder, string Name)> mods) => Said.Add("moved " + (site == "solona.art" ? "" : $"to {site} ") + string.Join(",", mods.Select(m => m.Name)));
        public void Available(IReadOnlyList<(string Folder, string Name)> mods) => Said.Add("available " + string.Join(",", mods.Select(m => m.Name)));
        public void Problem(string text, string? folder) => Said.Add("problem " + text);
    }

    private sealed class Site : IDisposable
    {
        public readonly TempFolder Temp = new();
        public readonly JsonObject Feed = new() { ["schema"] = 1, ["download"] = "https://solona.art/dl/{slug}?update=1", ["mods"] = new JsonArray(), ["hidden"] = new JsonArray(), ["renames"] = new JsonObject() };
        public readonly Dictionary<string, byte[]> Packs = [];
        public readonly FakeHttp Http;
        public PenumbraSim Sim;
        public SettingsStore Store;
        public Configuration Config => Store.Current;
        public readonly Notices Notices = new();
        public Updater Updater = null!;
        public ModSwap Swap = null!;
        public Pictures Pictures = null!;
        /// <summary>By address, as the feed gives it.</summary>
        public readonly Dictionary<string, byte[]> Images = [];
        /// <summary>Far from today, so that the files' real dates never count as "just now".</summary>
        public DateTime Now = new(2037, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        public string? NotNow;
        public bool FeedDown, LoggedIn = true;
        public Action? DuringDownload;
        public readonly List<string> Log = [];
        public long Free = long.MaxValue;
        public UpdateMode? OtherDefault;
        public IUpdateSource[] MoreSites = [];

        private readonly List<Task> background = [];
        private Task Background(Func<Task> work)
        {
            if (Queue != null) { Queue.Add(work); return Task.CompletedTask; }
            int held = Held;
            var t = work();
            if (Held == held) background.Add(t);   // a check the test holds back isn't waited for
            return t;
        }
        /// <summary>When set, background work waits here until the test runs it.</summary>
        public List<Func<Task>>? Queue;
        private int Held => MoreSites.OfType<FakeSite>().Sum(m => m.Held);

        public string Mods => Temp["mods"];
        public string ConfigFile => Temp[@"config\hebe.json"];

        public Site()
        {
            Directory.CreateDirectory(Mods);
            Sim = new PenumbraSim(Mods);
            Http = new FakeHttp(Answer);
            Store = null!;
            Reload();
        }

        private HttpResponseMessage Answer(HttpRequestMessage r)
        {
            if (r.RequestUri!.AbsolutePath == "/updates.json")
            {
                if (FeedDown) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                var body = Encoding.UTF8.GetBytes(Feed.ToJsonString());
                var tag = $"\"{PackBuilder.Sha(body)}\"";
                if (r.Headers.IfNoneMatch.Any(t => t.Tag == tag)) return new HttpResponseMessage(HttpStatusCode.NotModified);
                var ok = FakeHttp.Bytes(body);
                ok.Headers.ETag = new(tag);
                return ok;
            }
            if (r.RequestUri.AbsolutePath.StartsWith("/img/"))
                return Images.TryGetValue(r.RequestUri.PathAndQuery[1..], out var image) ? FakeHttp.Bytes(image) : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            DuringDownload?.Invoke();
            return Packs.TryGetValue(r.RequestUri.Segments[^1], out var pack) ? FakeHttp.Bytes(pack) : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        public Site Publish(string slug, PackBuilder pack, string? version = null, bool auto = true)
        {
            var zip = pack.Zip();
            Packs[slug] = zip;
            var list = Feed["mods"]!.AsArray();
            foreach (var old in list.Where(m => m!["slug"]!.GetValue<string>() == slug).ToList()) list.Remove(old);
            list.Add(FeedTests.Mod(slug, pack.Name.Replace(" - by Solona", ""), auto ? pack.Name : "", auto ? pack.Author : "", auto ? version ?? pack.Version : "", PackBuilder.Sha(zip), auto, zip.Length));
            return this;
        }

        /// <summary>Gives the mod a new picture on the site; its pack stays as it is.</summary>
        public Site Picture(string slug, string version, byte id = 0)
        {
            string src = $"img/{slug}/0-480.jpg?v={version}";
            Images[src] = PictureTests.Jpeg(id: id);
            Feed["mods"]!.AsArray().Single(m => m!["slug"]!.GetValue<string>() == slug)!["picture"] = PictureTests.Json(src);
            return this;
        }

        /// <summary>The mod's page stays open for a second: what the panel would show, by way of the updater.</summary>
        public PictureLook OpenPage(string folder = Iris)
        {
            PictureLook look = default;
            for (int i = 0; i < 10; i++) { look = Updater.PictureOf(folder) is { } p ? Pictures.Look(p) : default; Run(0.25); }
            return look;
        }

        public Site Install(PackBuilder pack, string? folder = null)
        {
            folder ??= pack.Name;
            pack.Folder(Path.Combine(Mods, folder));
            Sim.Add(folder);
            return this;
        }

        /// <summary>Reads the settings file again, as at a start.</summary>
        public Site Reload() { Store = new SettingsStore(ConfigFile, ["solona.art", .. MoreSites.Select(m => m.Id)], () => Now, Log.Add); return this; }

        public Site Begin()
        {
            var journal = new SwapJournal(Temp[@"config\journal.json"]);
            IUpdateSource source = new SolonaArtSource(Http);
            if (OtherDefault is { } d) source = new OtherSource(source, d);
            var sources = new UpdateSources([source, .. MoreSites]);
            Swap = new ModSwap(Sim, new OtherManagers(sources), journal, () => Now, Log.Add, _ => { });
            Pictures = new Pictures(sources, Temp[@"config\pictures"], () => Now, Background, Log.Add);
            Updater = new Updater(Sim, sources, Store, Swap, Notices,
                                  new UpdaterEnvironment(() => Now, Background, () => LoggedIn, () => NotNow, _ => Free, Log.Add));
            Sim.Deleted += Updater.ModDeleted;
            Sim.Added += Updater.ModAdded;
            return this;
        }

        public Site Run(double seconds = 20) { for (int i = 0; i < seconds * 4; i++) { Updater.Tick(); Task.WaitAll(background.ToArray()); background.Clear(); Now = Now.AddMilliseconds(250); } return this; }
        public Site Later(TimeSpan t) { Now += t; return Run(); }
        public string VersionOf(string folder = Iris) => PackMeta.OfFolder(Path.Combine(Mods, folder))!.Version;
        public ModView? View(string folder = Iris) => Updater.ViewOf(folder);
        public int ImagesAsked => Http.Addresses.Count(a => a.Contains("/img/"));
        public int Downloads => Http.Addresses.Count(a => a.Contains("/dl/"));
        public Site Restart() { Updater.Dispose(); Pictures.Dispose(); Sim = Sim.Restart(); Reload(); Http.Requests.Clear(); return Begin(); }
        public void Dispose() { Updater?.Dispose(); Pictures?.Dispose(); Sim.LetGo(); Temp.Dispose(); }
    }

    private sealed class OtherSource(IUpdateSource real, UpdateMode mode) : IUpdateSource
    {
        public string Id => real.Id;
        public string DisplayName => real.DisplayName;
        public UpdateMode DefaultMode => mode;
        public bool HasList => real.HasList;
        public bool Recognises(string? website) => real.Recognises(website);
        public Task Refresh(CancellationToken ct) => real.Refresh(ct);
        public MatchResult Match(InstalledMod mod, string? key) => real.Match(mod, key);
        public Task Download(Offer o, string f, IProgress<double>? p, CancellationToken ct) => real.Download(o, f, p, ct);
        public Task<byte[]> FetchPicture(Picture p, CancellationToken ct) => real.FetchPicture(p, ct);
        public void Dispose() => real.Dispose();
    }

    private static PackBuilder V1(string name = Iris, string site = "https://solona.art/mods/iris/") => new PackBuilder { Name = name, Website = site }.Group("Size", "Single", 0, "Small", "Large").File("a.txt", "1");
    private static PackBuilder V2(string name = Iris, string site = "https://solona.art/mods/iris/") => new PackBuilder { Name = name, Website = site, Version = "2.0.0" }.Group("Size", "Single", 0, "Tiny", "Small", "Large").File("a.txt", "2");

    /// <summary>An update that is ready and waits for the end of a fight.</summary>
    private static Site Waiting(bool asked)
    {
        var s = new Site { NotNow = "you are in combat" }.Publish("iris", V2()).Install(V1());
        if (asked) s.Config.SourceModes["solona.art"] = UpdateMode.NotifyOnly;
        s.Begin().Run();
        if (asked) { s.Updater.Update(Iris); s.Run(); }
        Assert.Contains("waiting", s.View()!.Text);
        return s;
    }

    [Theory] // [AC-sources-5]: the feed's rules 8, 3 and 1
    [InlineData("auto false", false)]
    [InlineData("auto false", true)]
    [InlineData("removed", false)]
    [InlineData("removed", true)]
    [InlineData("newer schema", false)]
    [InlineData("newer schema", true)]
    public void SiteStopsAWaitingUpdate(string how, bool asked)
    {
        using var s = Waiting(asked);
        if (how == "auto false") s.Publish("iris", V2(), auto: false);
        else if (how == "removed") s.Feed["mods"]!.AsArray().Clear();
        else s.Feed["schema"] = 2;
        s.Later(TimeSpan.FromHours(5));
        s.NotNow = null;
        s.Run(60);
        Assert.Equal("1.0.0", s.VersionOf());
        Assert.Empty(s.Notices.Said.Where(n => n.StartsWith("updated")));
    }

    [Fact] // [AC-sources-5]
    public void ASiteThatIsDown_StopsNothing()
    {
        using var s = Waiting(false);
        s.FeedDown = true;
        s.Later(TimeSpan.FromHours(5));
        s.NotNow = null;
        s.Run(60);
        Assert.Equal("2.0.0", s.VersionOf());
    }

    [Theory] // [AC-sources-5]
    [InlineData(false)]
    [InlineData(true)]
    public void NeverStopsAWaitingUpdate(bool asked)
    {
        using var s = Waiting(asked);
        s.Updater.Choose(Iris, UpdateMode.Never);
        s.NotNow = null;
        s.Run(60);
        Assert.Equal("1.0.0", s.VersionOf());
    }

    [Theory]
    [InlineData("ModRoot")]
    [InlineData("Mods")]
    public void PenumbraThatFailsEveryFrame_IsLoggedNowAndThen(string call)
    {
        using var s = new Site().Publish("iris", V1()).Install(V1()).Begin();
        s.Sim.Throws.Add(call);
        s.Run(120);
        Assert.InRange(s.Log.Count, 2, 6);   // 480 frames; the updater and the swap each say it once a minute
        s.Sim.Throws.Clear();
        s.Run();
        Assert.Contains("up to date", s.View()!.Text);
    }

    [Fact]
    public void NothingNew_NothingWritten()
    {
        using var s = new Site().Publish("iris", V1()).Install(V1()).Begin().Run();
        File.Delete(s.ConfigFile);   // any save would bring it back
        for (int i = 0; i < 12; i++) { s.Later(TimeSpan.FromHours(4)); s.Updater.ModAdded(Iris); s.Run(); }
        Assert.False(File.Exists(s.ConfigFile));
        Assert.False(Directory.Exists(Path.Combine(s.Mods, ".hebe")));
        Assert.Equal(0, s.Downloads);
        Assert.Empty(s.Log);
    }

    /// <summary>Runs through this many checks, with whatever makes the update fail.</summary>
    private static void Checks(Site s, int count)
    {
        for (int i = 0; i < count; i++)
        {
            s.Run(2);
            s.Sim.Throws.Clear();
            s.Run(60);
            s.Now += TimeSpan.FromHours(4);
        }
    }

    [Theory]
    [InlineData("Penumbra silent")]
    [InlineData("no room to unpack")]
    public void UpdateThatKeepsFailing_IsDownloadedTwiceThenDaily(string how)
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        if (how == "Penumbra silent") s.DuringDownload = () => s.Sim.Throws.Add("Add");   // just when the new version goes in
        else s.Free = 1 << 20;   // enough for the download
        s.Begin();
        Checks(s, 1);
        Assert.Equal(1, s.Downloads);
        Checks(s, 1);
        Assert.Equal(2, s.Downloads);
        Checks(s, 17);
        Assert.Equal(4, s.Downloads);
        Assert.Equal("1.0.0", s.VersionOf());
        Assert.Contains(how == "Penumbra silent" ? "Penumbra didn't answer" : "enough disk space", s.View()!.Text);
        (s.DuringDownload, s.Free) = (null, long.MaxValue);
        s.Updater.Update(Iris);
        s.Run(60);
        Assert.Equal("2.0.0", s.VersionOf());   // the button doesn't wait
    }

    [Fact]
    public void NewerPack_DoesntWaitForTheFailedOne()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        s.DuringDownload = () => s.Sim.Throws.Add("Add");
        s.Begin();
        Checks(s, 2);
        s.DuringDownload = null;
        s.Publish("iris", new PackBuilder { Name = Iris, Website = "https://solona.art/mods/iris/", Version = "3.0.0" }.File("a.txt", "3"));
        Checks(s, 1);
        Assert.Equal("3.0.0", s.VersionOf());
    }

    [Fact]
    public void NoRoomForTheDownload_TriedAtEveryCheck()
    {
        using var s = new Site { Free = 1 }.Publish("iris", V2()).Install(V1()).Begin();
        Checks(s, 3);
        Assert.Equal(0, s.Downloads);
        s.Free = long.MaxValue;
        Checks(s, 1);
        Assert.Equal("2.0.0", s.VersionOf());
    }

    [Fact] // [EDGE-sources-6]
    public void SwapBegunByAnOlderHebe_IsSolonaArts()
    {
        using var s = new Site().Publish("iris", V2()).Install(V2());
        string sha = PackBuilder.Sha(s.Packs["iris"]);
        new SwapJournal(s.Temp[@"config\journal.json"]).Save(new SwapRecord(s.Mods, Iris, SwapStage.Swapped, sha, Iris, "2.0.0", Iris, true, []));
        s.Begin().Run();
        Assert.Equal(("solona.art", sha), (s.Config.Mods[Iris].Source, s.Config.Mods[Iris].InstalledSha));
    }

    [Fact] // [AC-hebe-core-1]
    public void FreshInstall_UpdatesByItself()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1()).Begin();
        s.Sim.Choose(s.Sim.A, Iris, true, 3, ("Size", ["Large"]));
        s.Run();
        Assert.Equal("2.0.0", s.VersionOf());
        Assert.Equal("on 3 Size=Large", s.Sim.Describe(s.Sim.A, Iris));
        Assert.Equal(["updated Iris - by Solona"], s.Notices.Said);
        Assert.Equal("Hebe: up to date (2.0.0)", s.View()!.Text);
        Assert.True(s.View()!.CanReinstall);
        Assert.Equal(["https://solona.art/updates.json", "https://solona.art/dl/iris?update=1"], s.Http.Addresses);
        Assert.Equal([Iris], Directory.EnumerateFileSystemEntries(s.Mods).Select(Path.GetFileName));   // .hebe is gone
        Assert.Empty(Configuration.Parse(File.ReadAllBytes(s.ConfigFile)).SourceModes);   // [AC-hebe-core-2] an unchosen default isn't written
    }

    [Fact] // [AC-hebe-core-1] [AC-hebe-core-2]
    public void SolonaArt_DefaultMode_IsAutomatic() => Assert.Equal(UpdateMode.Automatic, new SolonaArtSource(new FakeHttp(_ => new())).DefaultMode);

    [Fact] // [AC-hebe-core-2]
    public void DefaultMode_ComesFromTheSource()
    {
        using var s = new Site { OtherDefault = UpdateMode.NotifyOnly }.Publish("iris", V2()).Install(V1()).Begin().Run();
        Assert.Equal("1.0.0", s.VersionOf());
        Assert.Equal(["available Iris"], s.Notices.Said);
    }

    [Fact] // [AC-hebe-core-3]
    public void NotifyOnly_DownloadsNothingUntilUpdate()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        s.Config.SourceModes["solona.art"] = UpdateMode.NotifyOnly;
        s.Begin().Run().Later(TimeSpan.FromHours(5));
        Assert.Equal(0, s.Downloads);
        Assert.Equal(["available Iris"], s.Notices.Said);   // once, not at every check
        Assert.Equal("Hebe: 2.0.0 is available", s.View()!.Text);
        s.Updater.Update(Iris);
        s.Run();
        Assert.Equal("2.0.0", s.VersionOf());
    }

    [Fact] // [AC-hebe-core-2]
    public void OneModsChoice_WinsOverTheSource()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        s.Config.Mods[Iris] = new ModRecord { Choice = UpdateMode.Never };
        s.Begin().Run();
        Assert.Equal(0, s.Downloads);
        Assert.Empty(s.Notices.Said);
        Assert.True(s.View()!.CanUpdate);
        s.Updater.Choose(Iris, null);
        s.Run();
        Assert.Equal("2.0.0", s.VersionOf());
    }

    [Theory] // [AC-hebe-core-7]
    [InlineData("size")]
    [InlineData("hash")]
    [InlineData("pack")]
    [InlineData("missing")]
    public void NothingTouchedBeforeChecksPass(string wrong)
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        var entry = s.Feed["mods"]![0]!;
        if (wrong == "size") entry["size"] = 5;
        if (wrong == "hash") entry["sha256"] = FeedTests.Sha1;
        if (wrong == "missing") s.Packs.Clear();
        if (wrong == "pack")
        {
            s.Packs["iris"] = [1, 2, 3];
            (entry["size"], entry["sha256"]) = (3, PackBuilder.Sha([1, 2, 3]));
        }
        s.Begin().Run();
        Assert.Equal("1.0.0", s.VersionOf());
        Assert.Empty(s.Sim.Writes);
        Assert.Single(s.Sim.Events);   // only the test's own Add
        Assert.StartsWith("Hebe: the update didn't work: ", s.View()!.Text);
    }

    [Fact] // [EDGE-hebe-core-13]
    public void Mismatch_OrNotFound_OncePerDay()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        var pack = s.Packs["iris"];
        s.Packs.Clear();
        s.Begin().Run().Later(TimeSpan.FromHours(5)).Later(TimeSpan.FromHours(5));
        Assert.Equal(1, s.Downloads);
        Assert.False(s.View()!.CanUpdate);
        s.Updater.Update(Iris);
        s.Run();
        Assert.Equal(1, s.Downloads);
        s.Restart().Run();
        Assert.Equal(0, s.Downloads);
        s.Packs["iris"] = pack;
        s.Later(TimeSpan.FromHours(15));
        Assert.Equal("2.0.0", s.VersionOf());
    }

    [Fact] // [AC-hebe-core-1] rule 7
    public void StoredHash_MovesOnInstallAndReinstall_NotOnPoll()
    {
        using var s = new Site().Publish("iris", V1()).Install(V1()).Begin().Run();
        string first = s.Config.Mods[Iris].BaselineSha!;
        var changed = V1().File("extra.txt", "same version, new file");
        s.Config.Mods[Iris].Choice = UpdateMode.Never;
        s.Publish("iris", changed).Later(TimeSpan.FromHours(5));
        Assert.Equal(first, s.Config.Mods[Iris].BaselineSha);
        Assert.Equal("Hebe: a new version is available", s.View()!.Text);
        s.Updater.Update(Iris);
        s.Run();
        Assert.Equal(PackBuilder.Sha(s.Packs["iris"]), s.Config.Mods[Iris].BaselineSha);
        File.WriteAllText(Path.Combine(s.Mods, Iris, "a.txt"), "edited");
        s.Updater.Update(Iris);   // Reinstall is the same button
        s.Run();
        Assert.Equal("1", File.ReadAllText(Path.Combine(s.Mods, Iris, "a.txt")));
    }

    [Fact] // [EDGE-hebe-core-9]
    public void PackWithALowerVersionThanTheFeed_InstalledOnce()
    {
        using var s = new Site().Publish("iris", V2(), version: "3.0").Install(V1()).Begin().Run().Later(TimeSpan.FromHours(5)).Later(TimeSpan.FromHours(5));
        Assert.Equal(1, s.Downloads);
    }

    [Fact] // [AC-hebe-core-9] rule 10
    public void Polling_EveryFourHours_SendsIfNoneMatch()
    {
        using var s = new Site { LoggedIn = false }.Publish("iris", V1()).Install(V1()).Begin().Run();
        Assert.Empty(s.Http.Requests);
        s.LoggedIn = true;
        s.Run().Later(TimeSpan.FromHours(3));
        Assert.Single(s.Http.Requests);
        s.Later(TimeSpan.FromHours(1));
        Assert.Equal(2, s.Http.Requests.Count);
        Assert.NotEmpty(s.Http.Requests[1].Headers.IfNoneMatch);
        s.Updater.CheckNow();
        s.Run(1);
        Assert.Equal(2, s.Http.Requests.Count);   // within the minute
        s.Later(TimeSpan.FromMinutes(2));
        s.Updater.CheckNow();
        s.Run(1);
        Assert.Equal(3, s.Http.Requests.Count);
    }

    [Fact] // [EDGE-hebe-core-1] [EDGE-hebe-core-2]
    public void BadFeed_KeepsLastGood_NewerSchemaStops()
    {
        using var s = new Site().Publish("iris", V1()).Install(V1()).Begin().Run();
        s.FeedDown = true;
        s.Later(TimeSpan.FromHours(5));
        Assert.StartsWith("Hebe: up to date", s.View()!.Text);
        Assert.Contains("couldn't be read", s.Updater.Settings.Status);
        Assert.Empty(s.Notices.Said);
        s.FeedDown = false;
        s.Publish("iris", V2()).Feed["schema"] = 2;
        s.Later(TimeSpan.FromHours(5));
        Assert.Equal("Hebe needs an update to read solona.art's list.", s.Updater.Settings.Status);
        Assert.Equal("1.0.0", s.VersionOf());
        Assert.Equal(0, s.Downloads);
    }

    [Fact] // [AC-hebe-core-10]
    public void OtherAuthor_AsksOnce_ThenUpdates()
    {
        var mine = V1();
        mine.Author = "Someone Else";
        using var s = new Site().Publish("iris", V2()).Install(mine).Begin().Run();
        Assert.Equal("1.0.0", s.VersionOf());
        Assert.Equal("This copy says it is by Someone Else, not Solona. Update it from solona.art?", s.View()!.Text);
        Assert.Equal([(Iris, Iris)], s.Updater.Settings.Questions);
        s.Updater.Update(Iris);
        s.Run();
        Assert.Equal("1.0.0", s.VersionOf());
        s.Updater.Refuse(Iris, "solona.art");
        s.Run();
        Assert.Empty(s.Updater.Settings.Questions);
        s.Updater.AskAgain(Iris);
        s.Updater.AcceptAuthor(Iris, "solona.art");
        s.Run();
        Assert.Equal("2.0.0", s.VersionOf());
    }

    [Fact] // [AC-hebe-core-10]
    public void NoWebsite_NeedsConfirmation()
    {
        using var s = new Site().Publish("iris", V2(site: "")).Install(V1(site: "")).Begin().Run();
        Assert.Equal("Is this Iris from solona.art?", s.View()!.Text);
        Assert.Equal(0, s.Downloads);
        s.Updater.Confirm(Iris, "solona.art", "iris");
        s.Run();
        Assert.Equal("2.0.0", s.VersionOf());
    }

    [Fact] // [AC-hebe-core-10] rule 8
    public void NoAutoEntry_ShowsLink()
    {
        using var s = new Site().Publish("iris", V2(), auto: false).Install(V1()).Begin().Run();
        Assert.Equal("https://solona.art/mods/iris/", s.View()!.Page);
        Assert.False(s.View()!.CanUpdate);
        s.Updater.Update(Iris);
        s.Run();
        Assert.Equal(0, s.Downloads);
    }

    [Fact] // [AC-hebe-core-8]
    public void UnknownMod_DrawsNothing()
    {
        using var s = new Site().Publish("iris", V1()).Install(V1("Other", "https://example.com")).Begin().Run();
        Assert.Null(s.View("Other"));
        Assert.Null(s.View("never heard of it"));
    }

    [Theory] // [AC-hebe-core-14]
    [InlineData("Iris - by Solona", true, "https://solona.art/mods/iris/")]
    [InlineData("Iris - by Solona", true, "")]
    [InlineData("hs-iris-1.0", false, "https://heliosphere.app/mod/abcd")]
    [InlineData("hs-iris-1.0", false, "")]
    public void HeliospheresMods_LeftAlone(string folder, bool marker, string website)
    {
        using var s = new Site().Publish("iris", V2());
        var pack = V1(site: website);
        if (marker) pack.File("heliosphere.json", "{");
        s.Install(pack, folder);
        s.Begin().Run();
        s.Updater.Update(folder);
        s.Updater.Confirm(folder, "solona.art", "iris");
        s.Run();
        Assert.Null(s.View(folder));
        Assert.Equal(0, s.Downloads);
        Assert.Empty(s.Sim.Writes);
        Assert.Equal(pack.Files.Count + 1, Directory.EnumerateFiles(Path.Combine(s.Mods, folder)).Count());
        Assert.Equal("1.0.0", s.VersionOf(folder));
        Assert.Empty(s.Updater.Settings.Questions);
    }

    [Fact] // [EDGE-hebe-core-48]
    public void HeliosphereTakesOver_DuringDownload()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        s.DuringDownload = () => File.WriteAllText(Path.Combine(s.Mods, Iris, "heliosphere.json"), "{}");
        s.Begin().Run();
        Assert.Equal("1.0.0", s.VersionOf());
        Assert.Null(s.View());
        Assert.Empty(s.Notices.Said);
    }

    [Fact] // [AC-hebe-core-11]
    public void WaitsForSafeMoment()
    {
        using var s = new Site { NotNow = "in combat" }.Publish("iris", V2()).Install(V1()).Begin().Run();
        Assert.Equal("1.0.0", s.VersionOf());
        Assert.Equal("Hebe: waiting: in combat", s.View()!.Text);
        s.NotNow = null;
        s.Run();
        Assert.Equal("2.0.0", s.VersionOf());
    }

    [Fact] // [AC-hebe-core-11] [AC-hebe-core-1]
    public void SeveralMods_OneAtATime_OneNotification()
    {
        using var s = new Site();
        foreach (var n in new[] { "One", "Two", "Three" })
            s.Publish(n.ToLowerInvariant(), V2(n, $"https://solona.art/mods/{n.ToLowerInvariant()}/")).Install(V1(n, $"https://solona.art/mods/{n.ToLowerInvariant()}/"));
        int most = 0;
        s.DuringDownload = () => most = Math.Max(most, Directory.EnumerateFileSystemEntries(Path.Combine(s.Mods, ".hebe", "new")).Count());
        s.Begin().Run(60);
        Assert.All(new[] { "One", "Two", "Three" }, n => Assert.Equal("2.0.0", s.VersionOf(n)));
        Assert.Equal(0, most);
        Assert.Single(s.Notices.Said);
        Assert.StartsWith("updated ", s.Notices.Said[0]);
    }

    [Fact] // [EDGE-hebe-core-11]
    public void TwoCopies_AreIndependent()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1()).Install(V1(), "Iris copy");
        s.Config.Mods["Iris copy"] = new ModRecord { Choice = UpdateMode.Never };
        s.Begin().Run(40);
        Assert.Equal(("2.0.0", "1.0.0"), (s.VersionOf(), s.VersionOf("Iris copy")));
    }

    [Fact] // [EDGE-hebe-core-30]
    public void TemporaryHolder_WaitsADay_ButtonGoesAhead()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        s.Sim.Temporary.Add(Iris);
        s.Begin().Run().Later(TimeSpan.FromHours(20));
        Assert.Equal("1.0.0", s.VersionOf());
        Assert.Contains("another plugin", s.View()!.Text);
        Assert.True(s.View()!.CanUpdate);
        s.Updater.Update(Iris);
        s.Run();
        Assert.Equal("2.0.0", s.VersionOf());

        using var day = new Site().Publish("iris", V2()).Install(V1());
        day.Sim.Temporary.Add(Iris);
        day.Begin().Run().Later(TimeSpan.FromHours(25));
        Assert.Equal("2.0.0", day.VersionOf());
    }

    [Fact] // [EDGE-hebe-core-43] [EDGE-hebe-core-21]
    public void FolderInUse_ToldAfterFiveTries()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        using (File.OpenRead(Path.Combine(s.Mods, Iris, "a.txt")))
        {
            s.Begin().Run(200);
            Assert.Empty(s.Notices.Said);
            s.Run(120);
            Assert.Single(s.Notices.Said);
            Assert.Contains("Close any window", s.View()!.Text);
        }
        s.Run(120);
        Assert.Equal("2.0.0", s.VersionOf());
    }

    [Fact] // [EDGE-hebe-core-38]
    public void HeldUnpackedFolder_InstalledModUntouched()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        var tmp = Path.Combine(s.Mods, ".hebe", "tmp", Iris);
        Directory.CreateDirectory(tmp);
        File.WriteAllText(Path.Combine(tmp, "x"), "");
        using (File.OpenRead(Path.Combine(tmp, "x")))
        {
            s.Begin().Run();
            Assert.Equal("1.0.0", s.VersionOf());
            Assert.Empty(s.Sim.Writes);
        }
        s.Later(TimeSpan.FromHours(5));
        Assert.Equal("2.0.0", s.VersionOf());
    }

    [Fact] // [EDGE-hebe-core-17]
    public void NoSpace_SaysSo()
    {
        using var s = new Site { Free = 100 }.Publish("iris", V2()).Install(V1()).Begin().Run();
        Assert.Contains("disk space", s.View()!.Text);
        Assert.Equal(0, s.Downloads);
        Assert.True(s.View()!.CanUpdate);
    }

    [Fact] // [EDGE-hebe-core-24] [EDGE-hebe-core-40]
    public void OwnEvents_Ignored_ThroughRollback()
    {
        var bad = V2();
        bad.Broken = true;
        using var s = new Site().Publish("iris", bad).Install(V1());
        s.Config.Mods[Iris] = new ModRecord { AuthorAccepted = true, ConfirmedKey = "iris" };
        s.Begin().Run();
        Assert.Equal("1.0.0", s.VersionOf());
        Assert.Contains("Penumbra couldn't load", s.View()!.Text);
        Assert.Equal((true, "iris"), (s.Config.Mods[Iris].AuthorAccepted, s.Config.Mods[Iris].ConfirmedKey));
        Assert.NotNull(s.Config.Mods[Iris].TriedSha);
        Assert.Empty(s.Notices.Said);
    }

    [Fact] // [EDGE-hebe-core-35]
    public void Reinstalled_ForgetsHashKeepsChoice()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1()).Begin().Run();
        s.Config.Mods[Iris].Choice = UpdateMode.NotifyOnly;
        Directory.Delete(Path.Combine(s.Mods, Iris), true);
        s.Sim.Reload(Iris);
        s.Run();
        Assert.Equal((null, UpdateMode.NotifyOnly), (s.Config.Mods[Iris].InstalledSha, s.Config.Mods[Iris].Choice!.Value));
        s.Install(V1()).Run();
        Assert.Equal("Hebe: 2.0.0 is available", s.View()!.Text);
    }

    [Fact] // [EDGE-hebe-core-29]
    public void ModGoneOrRootChanged_DropsUpdate()
    {
        using var s = new Site { NotNow = "in a duty" }.Publish("iris", V2()).Install(V1()).Begin().Run();
        Directory.Delete(Path.Combine(s.Mods, Iris), true);
        s.Sim.Reload(Iris);
        s.NotNow = null;
        s.Run();
        Assert.False(Directory.Exists(Path.Combine(s.Mods, Iris)));

        using var moved = new Site { NotNow = "in a duty" }.Publish("iris", V2()).Install(V1()).Begin().Run();
        Directory.CreateDirectory(moved.Temp["other"]);
        moved.Sim.Root = moved.Temp["other"];
        moved.NotNow = null;
        moved.Run();
        Assert.Equal("1.0.0", moved.VersionOf());
    }

    [Fact] // [EDGE-hebe-core-34]
    public void UnreadableConfig_NotifyOnly_KeepsBadCopy()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        Directory.CreateDirectory(Path.GetDirectoryName(s.ConfigFile)!);
        File.WriteAllText(s.ConfigFile, "{ half a fi");
        s.Reload();
        s.Begin().Run();
        Assert.Equal(0, s.Downloads);
        Assert.Equal(UpdateMode.NotifyOnly, s.Updater.Settings.Sites.Single().Mode);
        Assert.Equal("{ half a fi", File.ReadAllText(s.ConfigFile + ".bad"));
    }

    [Fact] // [AC-sources-1] [EDGE-sources-36]
    public void SettingsInUse_EverythingWaits_ClicksCountLater()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        Directory.CreateDirectory(Path.GetDirectoryName(s.ConfigFile)!);
        File.WriteAllText(s.ConfigFile, """{"HidePictures":true}""");
        using (new FileStream(s.ConfigFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            s.Reload().Begin().Run();
            s.Updater.Choose(Iris, UpdateMode.Never);
            s.Run(100);
            Assert.Empty(s.Http.Requests);
            Assert.Equal((0, false), (s.Updater.Settings.Sites.Count, s.Updater.Settings.CanCheck));
            Assert.Contains("keeps trying", s.Updater.Settings.Status);
            Assert.StartsWith("problem Hebe can't read its own settings", Assert.Single(s.Notices.Said));
        }
        s.Run();
        Assert.Equal(("1.0.0", 0), (s.VersionOf(), s.Downloads));
        var saved = Configuration.Parse(File.ReadAllBytes(s.ConfigFile));
        Assert.Equal((UpdateMode.Never, true), (saved.Mods[Iris].Choice, saved.HidePictures));
    }

    [Fact] // [EDGE-hebe-previews-16]
    public void UnreadableSettings_HidePictures()
    {
        using var s = new Site().Publish("iris", V1()).Picture("iris", "0123abcd").Install(V1());
        Directory.CreateDirectory(Path.GetDirectoryName(s.ConfigFile)!);
        File.WriteAllText(s.ConfigFile, "{ half a fi");
        s.Reload();
        s.Begin().Run();
        Assert.False(s.Updater.Settings.ShowPictures);
        Assert.Null(s.Updater.PictureOf(Iris));
        s.Updater.ShowPictures(true);
        s.Run(1);
        Assert.Equal(PictureKind.Ready, s.OpenPage().Kind);
    }

    [Fact] // [AC-hebe-previews-1] [AC-hebe-previews-8]
    public void Pictures_ShowOnThePage_AndStayInHebesFolder()
    {
        using var s = new Site().Publish("iris", V1()).Picture("iris", "0123abcd", 7).Install(V1()).Begin().Run();
        string[] Tree() => Directory.EnumerateFiles(s.Mods, "*", SearchOption.AllDirectories).Order().Select(f => $"{f} {PackBuilder.Sha(File.ReadAllBytes(f))} {File.GetLastWriteTimeUtc(f):O}").ToArray();
        var before = Tree();
        Assert.True(s.Updater.Settings.ShowPictures);   // unless told otherwise
        var look = s.OpenPage();
        Assert.Equal(PictureKind.Ready, look.Kind);
        Assert.Equal(PictureTests.Jpeg(id: 7), File.ReadAllBytes(look.Path!));
        Assert.StartsWith(s.Temp[@"config\pictures"], look.Path);
        Assert.Equal(before, Tree());
        Assert.Empty(Directory.EnumerateDirectories(s.Mods, ".hebe"));
    }

    [Fact] // [AC-hebe-previews-2]
    public void NewPicture_ShowsAfterTheNextCheck()
    {
        using var s = new Site().Publish("iris", V1()).Picture("iris", "0123abcd").Install(V1()).Begin().Run();
        s.OpenPage();
        s.Picture("iris", "89abcdef", 9);
        s.Run();
        Assert.EndsWith("iris.0123abcd.jpg", s.OpenPage().Path);
        s.Later(SourceChecks.Every);
        Assert.Equal(PictureTests.Jpeg(id: 9), File.ReadAllBytes(s.OpenPage().Path!));
        Assert.Equal("iris.89abcdef.jpg", Path.GetFileName(Assert.Single(Directory.EnumerateFiles(s.Temp[@"config\pictures\solona.art"]))));
        Assert.Equal(0, s.Downloads);
    }

    [Fact] // [AC-update-ribbon-1] [AC-update-ribbon-2] [AC-update-ribbon-7] [EDGE-update-ribbon-5]
    public void UpdateWaiting_NotifyOnly_UntilUpdated()
    {
        using var s = new Site().Publish("iris", V2()).Picture("iris", "0123abcd").Install(V1());
        s.Config.SourceModes["solona.art"] = UpdateMode.NotifyOnly;
        s.Begin().Run();
        Assert.True(s.View()!.UpdateWaiting);
        s.Updater.Choose(Iris, UpdateMode.Never);
        s.Run(1);
        Assert.False(s.View()!.UpdateWaiting);
        s.Updater.Choose(Iris, null);
        s.Run(1);
        Assert.True(s.View()!.UpdateWaiting);
        Assert.Equal(["available Iris"], s.Notices.Said);   // the tag adds no notification
        s.Updater.Update(Iris);
        s.Run();
        Assert.Equal("2.0.0", s.VersionOf());
        Assert.False(s.View()!.UpdateWaiting);
    }

    [Fact] // [AC-update-ribbon-1] [AC-update-ribbon-2] [EDGE-update-ribbon-2]
    public void UpdateWaiting_Automatic_WhileHeldUp()
    {
        using var s = new Site { NotNow = "in combat" }.Publish("iris", V2()).Install(V1()).Begin().Run();
        Assert.True(s.View()!.UpdateWaiting);
        s.NotNow = null;
        s.Run();
        Assert.Equal("2.0.0", s.VersionOf());
        Assert.False(s.View()!.UpdateWaiting);
    }

    [Fact] // [EDGE-update-ribbon-6]
    public void UpdateWaiting_ByName_OnlyAfterYes()
    {
        using var s = new Site().Publish("iris", V2()).Picture("iris", "0123abcd").Install(V1(site: ""));
        s.Config.SourceModes["solona.art"] = UpdateMode.NotifyOnly;
        s.Begin().Run();
        Assert.NotNull(s.Updater.PictureOf(Iris));
        Assert.False(s.View()!.UpdateWaiting);
        s.Updater.Confirm(Iris, "solona.art", s.View()!.Suggestions[0].Offer.Key);
        s.Run(1);
        Assert.True(s.View()!.UpdateWaiting);
    }

    [Fact] // [AC-hebe-previews-6] [AC-update-ribbon-5]
    public void PicturesOff_NothingOnThePage_NothingAsked()
    {
        using var s = new Site().Publish("iris", V1()).Picture("iris", "0123abcd").Install(V1()).Begin().Run();
        s.Updater.ShowPictures(false);
        s.Run(1);
        for (int i = 0; i < 2; i++)
        {
            Assert.False(s.Updater.Settings.ShowPictures);
            Assert.NotNull(s.View());
            Assert.Null(s.Updater.PictureOf(Iris));
            Assert.Equal(PictureKind.None, s.OpenPage().Kind);
            Assert.Equal(0, s.ImagesAsked);
            s.Restart().Run();
        }
        s.Updater.ShowPictures(true);
        s.Run(1);
        Assert.Equal(PictureKind.Ready, s.OpenPage().Kind);
    }

    [Fact] // [AC-hebe-previews-7]
    public void OlderCopyWithoutAWebsite_HasItsPicture_AndIsStillAskedAbout()
    {
        using var s = new Site().Publish("iris", V2()).Picture("iris", "0123abcd").Install(V1(site: "")).Begin().Run();
        Assert.Equal(PictureKind.Ready, s.OpenPage().Kind);
        Assert.Single(s.View()!.Suggestions);
        Assert.Equal("1.0.0", s.VersionOf());   // a picture is not a yes
        Assert.Equal(0, s.Downloads);
    }

    [Fact] // [AC-hebe-previews-7]
    public void HeliosphereMod_HasNoPicture()
    {
        using var s = new Site { NotNow = "in combat" }.Publish("iris", V1()).Picture("iris", "0123abcd").Install(V1().FromHeliosphere(), "hs-Iris-1.0.0-abc").Begin().Run();
        Assert.Equal(PictureKind.None, s.OpenPage("hs-Iris-1.0.0-abc").Kind);
        Assert.Equal(0, s.ImagesAsked);
    }

    [Fact] // [AC-hebe-previews-9]
    public void FeedWithoutPictures_StillUpdates()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1()).Begin().Run();
        Assert.Equal("2.0.0", s.VersionOf());
        Assert.Equal(PictureKind.None, s.OpenPage().Kind);
    }

    [Fact] // [AC-hebe-previews-10]
    public void FailedPicture_LeavesUpdatesAlone()
    {
        using var s = new Site { NotNow = "in combat" }.Publish("iris", V2()).Picture("iris", "0123abcd").Install(V1());
        s.Images.Clear();
        s.Begin().Run();
        Assert.Equal(PictureKind.None, s.OpenPage().Kind);
        Assert.Equal(1, s.ImagesAsked);
        s.NotNow = null;
        s.Run();
        Assert.Equal("2.0.0", s.VersionOf());
    }

    [Fact] // [EDGE-hebe-previews-21]
    public void RenamedMod_ShowsTheCurrentPicture()
    {
        using var s = new Site().Publish("iris", V1()).Picture("iris", "0123abcd").Install(V1(site: "https://solona.art/mods/old-iris/"));
        s.Feed["renames"]!["old-iris"] = "iris";
        s.Begin().Run();
        Assert.EndsWith("iris.0123abcd.jpg", s.OpenPage().Path);
    }

    [Fact] // [EDGE-hebe-core-34]
    public void MissingConfig_Automatic()
    {
        using var t = new TempFolder();
        Assert.Empty(new SettingsStore(t["none.json"], ["solona.art"], () => default, _ => { }).Current.SourceModes);
    }

    [Fact] // [EDGE-hebe-core-31]
    public void NoUsablePenumbra_SaysSoOnce()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        s.Sim.Usable = false;
        s.Begin().Run(200);
        Assert.Single(s.Notices.Said);
        Assert.Empty(s.Http.Requests);
    }

    [Fact] // [EDGE-hebe-core-36]
    public void Dispose_StopsADownload_LeftoversGoLater()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        s.DuringDownload = () => s.Updater.Dispose();
        s.Begin().Run(2);
        Assert.Equal("1.0.0", s.VersionOf());
        s.DuringDownload = null;
        s.Restart().Run();
        Assert.Equal("2.0.0", s.VersionOf());
        Assert.False(Directory.Exists(Path.Combine(s.Mods, ".hebe")));
    }

    [Fact] // [EDGE-hebe-core-19]
    public void OlderFormat_ConvertedByPenumbra_ChoicesKept()
    {
        var old = V2();
        old.FileVersion = 3;
        using var s = new Site().Publish("iris", old).Install(V1()).Begin();
        s.Sim.Choose(s.Sim.A, Iris, true, 0, ("Size", ["Large"]));
        s.Run();
        Assert.Equal("on 0 Size=Large", s.Sim.Describe(s.Sim.A, Iris));
    }

    [Fact] // [AC-hebe-core-9]
    public void SettingsView_ModeCheckAndAnswers()
    {
        using var s = new Site().Publish("iris", V1()).Install(V1()).Begin().Run();
        Assert.Equal(("solona.art", UpdateMode.Automatic, false), (s.Updater.Settings.Sites.Single().Name, s.Updater.Settings.Sites.Single().Mode, s.Updater.Settings.CanCheck));
        Assert.StartsWith("Last checked at ", s.Updater.Settings.Status);
        s.Run(60);
        Assert.True(s.Updater.Settings.CanCheck);
        s.Updater.ChooseForSource("solona.art", UpdateMode.NotifyOnly);
        s.Run(1);
        Assert.Equal(UpdateMode.NotifyOnly, Configuration.Parse(File.ReadAllBytes(s.ConfigFile)).SourceModes["solona.art"]);
    }

    [Fact]
    public void Notice_FiveNamesAndMore() =>
        Assert.Equal("1\n2\n3\n4\n5\nand 2 more", NoticeText.Names(Enumerable.Range(1, 7).Select(i => ("f", i.ToString())).ToList()));

    [Fact] // [AC-hebe-core-10]
    public void Suggestion_RefusedByMistake_CanBeUndone()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1(site: "")).Begin().Run();
        Assert.Single(s.View()!.Suggestions);
        s.Updater.Refuse(Iris, "solona.art");
        s.Run();
        Assert.True(s.View()!.CanAskAgain);
        Assert.Empty(s.Updater.Settings.Questions);
        s.Updater.AskAgain(Iris);
        s.Run();
        Assert.Single(s.View()!.Suggestions);
        Assert.Equal("1.0.0", s.VersionOf());
    }

    [Theory] // [AC-hebe-core-1]
    [InlineData("blocked")]
    [InlineData("failed")]
    [InlineData("removed")]
    [InlineData("never")]
    public void FirstUpdateIsAnnounced_WhateverHappensToTheSecond(string second)
    {
        const string Rose = "Rose - by Solona";
        using var s = new Site().Publish("iris", V2()).Publish("rose", V2(Rose, "https://solona.art/mods/rose/")).Install(V1()).Install(V1(Rose, "https://solona.art/mods/rose/"));
        int downloads = 0;
        s.DuringDownload = () =>
        {
            if (++downloads != 2) return;
            string other = s.VersionOf() == "2.0.0" ? Rose : Iris;
            if (second == "blocked") s.Sim.Temporary.Add(other);
            if (second == "failed") s.Packs.Clear();
            if (second == "removed") { Directory.Delete(Path.Combine(s.Mods, other), true); s.Updater.ModDeleted(other); }
            if (second == "never") s.Updater.Choose(other, UpdateMode.Never);
        };
        s.Begin().Run(60);
        Assert.Equal(2, downloads);
        Assert.Single(s.Notices.Said, n => n.StartsWith("updated "));
    }

    [Fact] // [EDGE-hebe-core-14]
    public void CutDownload_KeepsTheHash_TriesAtTheNextCheck()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        s.Config.Mods[Iris] = new ModRecord { BaselineSha = FeedTests.Sha1 };
        s.DuringDownload = () => throw new HttpRequestException("cut");
        s.Begin().Run();
        Assert.Equal(1, s.Downloads);
        Assert.Equal(FeedTests.Sha1, s.Config.Mods[Iris].BaselineSha);
        Assert.Null(s.Config.Mods[Iris].TriedSha);
        Assert.Equal("1.0.0", s.VersionOf());
        s.DuringDownload = null;
        s.Later(TimeSpan.FromHours(4));
        Assert.Equal("2.0.0", s.VersionOf());
    }

    [Fact]
    public void RenamedFolder_KeepsTheChoice()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        s.Config.Mods[Iris] = new ModRecord { Choice = UpdateMode.Never };
        s.Begin().Run();
        Directory.Move(Path.Combine(s.Mods, Iris), Path.Combine(s.Mods, "Mine"));
        s.Sim = s.Sim.Restart();
        s.Updater.ModMoved(Iris, "Mine");
        Assert.Equal(UpdateMode.Never, s.Run().Config.Mods["Mine"].Choice);
        Assert.False(s.Config.Mods.ContainsKey(Iris));
        Assert.Equal(0, s.Downloads);
    }

    [Fact]
    public void Batch_OldVersionsGoAsItRuns()
    {
        const string Rose = "Rose - by Solona";
        using var s = new Site().Publish("iris", V2()).Publish("rose", V2(Rose, "https://solona.art/mods/rose/")).Install(V1()).Install(V1(Rose, "https://solona.art/mods/rose/"));
        s.NotNow = null;
        int downloads = 0;
        s.DuringDownload = () => { if (++downloads == 2) s.NotNow = "in combat"; };   // the second one waits
        s.Begin().Run(30);
        Assert.Equal(2, downloads);
        var trash = Path.Combine(s.Mods, ".hebe", "trash");
        Assert.True(!Directory.Exists(trash) || !Directory.EnumerateFileSystemEntries(trash).Any());
        Assert.Empty(new Workspace(s.Mods).SetAside());
    }

    [Theory] // [AC-hebe-core-10]
    [InlineData("", "Solona")]
    [InlineData("https://solona.art/mods/iris/", "Someone")]
    public void Questions_OnlyWhenTheSiteIsNewer(string site, string author)
    {
        using var s = new Site().Publish("iris", V1());
        var mine = V1(site: site);
        mine.Author = author;
        s.Install(mine).Begin().Run();
        Assert.Empty(s.Updater.Settings.Questions);
        Assert.Null(s.View());
        s.Publish("iris", V1().File("b.txt", "same version, new pack")).Later(TimeSpan.FromHours(5));
        Assert.Single(s.Updater.Settings.Questions);
        s.Publish("iris", V2()).Later(TimeSpan.FromHours(5));
        Assert.Single(s.Updater.Settings.Questions);
        Assert.Equal("1.0.0", s.VersionOf());
        Assert.Equal(0, s.Downloads);
    }

    [Fact] // [AC-hebe-core-14]
    public void HeliosphereTakesOver_WhilePuttingBack_OtherModsStillUpdate()
    {
        const string Rose = "Rose - by Solona";
        var bad = V2();
        bad.Broken = true;
        using var s = new Site().Publish("iris", bad).Publish("rose", V2(Rose, "https://solona.art/mods/rose/")).Install(V1());
        s.Sim.HoldAfterAdd = true;
        s.Begin().Run(5);
        Assert.True(s.Swap.Busy);
        File.WriteAllText(Path.Combine(s.Mods, Iris, "heliosphere.json"), "{}");
        s.Sim.HoldAfterAdd = false;
        s.Sim.LetGo();
        s.Install(V1(Rose, "https://solona.art/mods/rose/"));
        s.Run(60);
        Assert.Equal("2.0.0", s.VersionOf(Rose));
        Assert.Null(s.View());
        Assert.Equal(["updated Rose - by Solona"], s.Notices.Said.Where(n => n.StartsWith("updated")));
    }

    [Fact]
    public void PutBackSlowlyAtStart_HebeKnowsTheModAgain()
    {
        using var s = new Site().Publish("iris", V1()).Install(V1());
        var ws = new Workspace(s.Mods);
        ws.Create();
        Directory.CreateDirectory(Path.GetDirectoryName(ws.Old(Iris))!);
        Directory.Move(ws.Mod(Iris), ws.Old(Iris));
        s.Sim = s.Sim.Restart();
        using (File.OpenRead(Path.Combine(ws.Old(Iris), "a.txt")))
        {
            s.Begin().Run(5);
            Assert.Null(s.View());
        }
        s.Run();
        Assert.Equal("Hebe: up to date (1.0.0)", s.View()!.Text);
    }

    [Fact]
    public void HolderGone_NextWaitStartsAnew()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        s.Sim.Temporary.Add(Iris);
        s.Begin().Run();
        Assert.NotNull(s.Config.Mods[Iris].WaitingSince);
        using (File.OpenRead(Path.Combine(s.Mods, Iris, "a.txt")))
        {
            s.Sim.Temporary.Clear();
            s.Run();
            Assert.Equal("1.0.0", s.VersionOf());
            Assert.Null(s.Config.Mods[Iris].WaitingSince);
        }
    }

    [Fact]
    public void SettingsFolderNotWritable_SaysThat()
    {
        using var s = new Site().Publish("iris", V2()).Install(V1());
        Directory.CreateDirectory(s.Temp[@"config\journal.json.new"]);   // the journal can't be written
        s.Begin().Run(400);
        Assert.Contains("settings folder", Assert.Single(s.Notices.Said));
        Assert.Contains("settings folder", s.View()!.Text);
        Assert.Equal("1.0.0", s.VersionOf());
    }

    [Fact] // [AC-hebe-core-10]
    public void SeveralSuggestions_AskedOnlyWhenOneIsNewer()
    {
        // first alone, so its hash is remembered; then a second mod with the same name appears
        using var s = new Site().Publish("iris", V1()).Install(V1(site: "")).Begin().Run();
        s.Publish("iris-two", V1().File("other.txt", "another mod")).Later(TimeSpan.FromHours(5));
        Assert.Null(s.View());
        s.Publish("iris-two", V2()).Later(TimeSpan.FromHours(5));
        var offers = s.View()!.Suggestions;
        Assert.Equal(2, offers.Count);
        s.Updater.Confirm(Iris, "solona.art", offers.Single(o => o.Offer.Version == "1.0.0").Offer.Key);
        s.Run();
        Assert.Equal(0, s.Downloads);
        Assert.Equal("Hebe: up to date (1.0.0)", s.View()!.Text);
    }
}

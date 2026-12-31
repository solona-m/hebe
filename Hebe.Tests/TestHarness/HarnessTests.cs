using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Hebe.Core;
using Hebe.Gui;
using Hebe.Penumbra;
using Hebe.Settings;
using Hebe.Sources;
using Hebe.TestHarness;
using Hebe.Tests.Support;
using Hebe.Updates;
using Xunit;

namespace Hebe.Tests.TestHarness;

/// <summary>Hebe with its harness on, driven over HTTP; Penumbra is imitated.</summary>
public sealed class HarnessTests : IDisposable
{
    private const string Lamp = "Hebe QA Lamp", Real = "Real - by Someone";

    private sealed class Silent : INotices
    {
        public void Updated(IReadOnlyList<(string Folder, string Name)> mods) { }
        public void Moved(string site, IReadOnlyList<(string Folder, string Name)> mods) { }
        public void Available(IReadOnlyList<(string Folder, string Name)> mods) { }
        public void Problem(string text, string? folder) { }
    }

    private readonly TempFolder temp = new();
    private readonly PenumbraSim sim;
    private readonly JsonObject feed = new() { ["schema"] = 1, ["download"] = "https://solona.art/dl/{slug}?update=1", ["mods"] = new JsonArray(), ["hidden"] = new JsonArray(), ["renames"] = new JsonObject() };
    private readonly List<Task> background = [];
    private readonly HttpClient http = new();
    private Harness harness = null!;
    private Updater updater = null!;
    private Pictures pictures = null!;
    private SettingsStore store = null!;
    private DateTime now = new(2037, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private string token = "";
    private int port;
    private bool frozen, loggedIn = true, gameThread = true;
    private readonly List<string> said = [];

    private string Config => temp["config"];
    private string Mods => temp["mods"];

    public HarnessTests()
    {
        Directory.CreateDirectory(Config);
        Directory.CreateDirectory(Mods);
        sim = new PenumbraSim(Mods);
        File.WriteAllText(Path.Combine(Config, Harness.Marker), "");
    }

    private Task Background(Func<Task> work) { var t = work(); background.Add(t); return t; }

    private HarnessTests Start()
    {
        harness = Harness.Open(Config, true, TimeSpan.FromSeconds(frozen ? 0.2 : 20))!;
        var sources = new UpdateSources([new SolonaArtSource(new FakeHttp(_ => FakeHttp.Bytes(Encoding.UTF8.GetBytes(feed.ToJsonString())))), .. harness.Sites]);
        store = new SettingsStore(Path.Combine(Config, "hebe.json"), sources.All.Select(s => s.Id), () => now, harness.Log);
        var penumbra = harness.Wrap(sim);
        var swap = new ModSwap(penumbra, new OtherManagers(sources), new SwapJournal(Path.Combine(Config, "journal.json")), () => now, harness.Log, _ => { });
        updater = new Updater(penumbra, sources, store, swap, harness.Wrap(new Silent()), new UpdaterEnvironment(() => now, Background, () => loggedIn, () => null, _ => long.MaxValue, harness.Log));
        pictures = new Pictures(sources, Path.Combine(Config, "pictures"), () => now, Background, harness.Log);
        sim.Deleted += updater.ModDeleted;
        sim.Added += updater.ModAdded;
        harness.Start(updater, store, pictures, new HarnessGame(() => true, _ => { }, () => { }, f => { Directory.Delete(Path.Combine(Mods, f), true); sim.Reload(f); }, () => Task.FromResult(QaPicture.Jpeg), () => gameThread, said.Add));
        var session = JsonNode.Parse(File.ReadAllText(Path.Combine(Config, Harness.SessionFile)))!;
        (port, token) = (session["port"]!.GetValue<int>(), session["token"]!.GetValue<string>());
        return Run(3);
    }

    private HarnessTests Run(double seconds)
    {
        for (int i = 0; i < seconds * 4; i++) { Frame(); now = now.AddMilliseconds(250); }
        return this;
    }

    private void Frame()
    {
        updater.Tick();
        harness.Tick();
        Task.WaitAll(background.ToArray());
        background.Clear();
    }

    private (int Status, JsonNode? Body) Send(HttpMethod method, string path, object? body = null, Action<HttpRequestMessage>? change = null)
    {
        using var r = new HttpRequestMessage(method, $"http://127.0.0.1:{port}{path}") { Content = body == null ? null : new StringContent(System.Text.Json.JsonSerializer.Serialize(body)) };
        r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        change?.Invoke(r);
        var sent = http.SendAsync(r);
        while (!sent.IsCompleted) { if (!frozen) harness.Tick(); Thread.Sleep(1); }
        using var answer = sent.Result;
        return ((int)answer.StatusCode, answer.Content.Headers.ContentType?.MediaType == "application/json" ? JsonNode.Parse(answer.Content.ReadAsStringAsync().Result) : null);
    }

    private JsonNode Get(string path) { var (status, body) = Send(HttpMethod.Get, path); Assert.Equal(200, status); return body!; }
    private JsonNode Post(string path, object body) { var (status, answer) = Send(HttpMethod.Post, path, body); Assert.True(status == 200, $"{path}: {status} {answer}"); Run(1); return answer!; }
    private string Refusal(string path, object body, int status) { var (got, answer) = Send(HttpMethod.Post, path, body); Assert.Equal(status, got); return answer!["error"]!["code"]!.GetValue<string>(); }

    private static object[] Size(params string[] options) => [new { name = "Size", type = "Single", @default = 0, options }];
    private JsonNode Mod(string folder = Lamp) => Get("/state")["mods"]!.AsArray().Single(m => m!["folder"]!.GetValue<string>() == folder)!;

    private void MakeLamp(string site = "qa-one")
    {
        var link = Post("/qa/publish", new { site, slug = "lamp", name = Lamp, version = "2.0", groups = Size("Tiny", "Small", "Large"), picture = true })["link"]!.GetValue<string>();
        Post("/qa/mod", new { folder = Lamp, version = "1.0", website = link, groups = Size("Small", "Large") });
        Check(site);
    }

    /// <summary>A site can be asked once a minute.</summary>
    private void Check(string site) { Run(61); Post("/click", new { action = "check", source = site }); }

    private void InstallReal()
    {
        new PackBuilder { Name = Real, Author = "Someone", Website = "" }.File("a.txt", "mine").Folder(Path.Combine(Mods, Real));
        sim.Add(Real);
    }

    [Theory] // [AC-sources-11] [EDGE-sources-32]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Off_WithoutDevOrMarker(bool dev, bool marker)
    {
        if (!marker) File.Delete(Path.Combine(Config, Harness.Marker));
        Assert.Null(Harness.Open(Config, dev));
    }

    [Fact] // [EDGE-sources-54]
    public void NoSites_OneSourceOnly()
    {
        File.WriteAllText(Path.Combine(Config, Harness.Marker), "no-sites\n");
        Start();
        Assert.Equal(["solona.art"], Get("/state")["sources"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()));
    }

    [Fact] // [AC-sources-10]
    public void OnlyThisSessionsClients()
    {
        Start();
        Assert.Equal(200, Send(HttpMethod.Get, "/health").Status);
        Assert.Equal(401, Send(HttpMethod.Get, "/health", change: r => r.Headers.Authorization = null).Status);
        Assert.Equal(401, Send(HttpMethod.Get, "/health", change: r => r.Headers.Authorization = new("Bearer", token[..^1])).Status);
        Assert.Equal(403, Send(HttpMethod.Get, "/health", change: r => r.Headers.Add("Origin", "https://example.com")).Status);
        Assert.Equal(403, Send(HttpMethod.Get, "/health", change: r => r.Headers.Host = "example.com").Status);
        Assert.Equal(404, Send(HttpMethod.Get, "/nothing").Status);
        Assert.DoesNotContain(token, Get("/log").ToJsonString());
    }

    private string Raw(string text)
    {
        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, port);
        client.ReceiveTimeout = 10_000;
        var stream = client.GetStream();
        stream.Write(Encoding.ASCII.GetBytes(text));
        client.Client.Shutdown(SocketShutdown.Send);
        return new StreamReader(stream).ReadToEnd();
    }

    [Fact] // [AC-sources-10]
    public void OddRequests_AreAnswered_AndTheServerGoesOn()
    {
        Start();
        Assert.StartsWith("HTTP/1.1 400", Raw("nonsense\r\n\r\n"));
        Assert.StartsWith("HTTP/1.1 400", Raw("GET /health HTTP/1.1\r\nHost: a\r\nHost: b\r\n\r\n"));
        Assert.StartsWith("HTTP/1.1 400", Raw("GET /health HTTP/1.1\r\nContent-Length: -1\r\n\r\n"));
        Assert.StartsWith("HTTP/1.1 400", Raw("POST /click HTTP/1.1\r\nContent-Length: 50\r\n\r\nshort"));
        Assert.StartsWith("HTTP/1.1 413", Raw("POST /click HTTP/1.1\r\nContent-Length: 65537\r\n\r\n"));
        Assert.StartsWith("HTTP/1.1 431", Raw("GET /health HTTP/1.1\r\nX: " + new string('a', HarnessServer.MaxHead + 100)));
        Assert.Equal("", Raw(""));
        Assert.Equal("bad-json", Refusal("/click", "not an object", 400));
        Assert.Equal("bad-json", Refusal("/click", new { action = "check", sauce = "qa-one" }, 400));
        Assert.Equal(200, Send(HttpMethod.Get, "/health").Status);
    }

    [Fact] // [AC-sources-10]
    public void GameNotAnswering_503_AndNothingHappensLater()
    {
        Start();
        harness.Dispose();
        frozen = true;
        Start();
        var (status, _) = Send(HttpMethod.Post, "/qa/mod", new { folder = Lamp, version = "1.0" });
        frozen = false;
        Assert.Equal(503, status);
        Run(5);
        Assert.False(Directory.Exists(Path.Combine(Mods, Lamp)));
    }

    [Fact] // [AC-sources-9]
    public void Update_KeepsOptionsAndPlace()
    {
        Start().MakeLamp();
        Assert.Equal("Newer", Mod()["verdict"]!.GetValue<string>());
        Assert.Contains(Get("/notices")["notices"]!.AsArray(), n => n!["kind"]!.GetValue<string>() == "available");
        Post("/qa/settings", new { folder = Lamp, collection = sim.A.Id, enabled = true, priority = 3, options = new { Size = new[] { "Large" } } });
        Post("/qa/place", new { folder = Lamp, name = "Hebe QA Other" });
        Post("/click", new { action = "update", folder = Lamp });
        Run(20);
        var mod = Get("/penumbra?folder=Hebe%20QA%20Lamp");
        Assert.Equal(("2.0", "Hebe QA Other"), (mod["version"]!.GetValue<string>(), mod["place"]!.GetValue<string>()));
        Assert.Equal("on 3 Size=Large", sim.Describe(sim.A, Lamp));
        Assert.Contains(Get("/notices")["notices"]!.AsArray(), n => n!["kind"]!.GetValue<string>() == "updated");
    }

    [Fact] // [AC-sources-9]
    public void Fault_PutsTheOldVersionBack()
    {
        Start().MakeLamp();
        Post("/qa/fault", new { folder = Lamp, call = "add", times = 1 });
        Post("/click", new { action = "update", folder = Lamp });
        Run(60);
        Assert.Equal("1.0", Mod()["version"]!.GetValue<string>());
        Assert.NotNull(Mod()["problem"]);
    }

    [Fact] // [AC-sources-9]
    public void PackChangedSinceTheCheck_Refused()
    {
        Start().MakeLamp();
        Post("/qa/publish", new { site = "qa-one", slug = "lamp", name = Lamp, version = "3.0" });
        Post("/click", new { action = "update", folder = Lamp });
        Run(20);
        Assert.Equal("1.0", Mod()["version"]!.GetValue<string>());
        Assert.Equal("Mismatch", Mod()["problem"]!.GetValue<string>());
        Assert.Equal("bad-group", Refusal("/qa/publish", new { site = "qa-one", slug = "x", name = Lamp, version = "1", groups = Size("a", null!) }, 400));
    }

    [Fact] // [AC-sources-9]
    public void SiteDown_SaysSo()
    {
        Start();
        Post("/qa/site", new { site = "qa-one", down = true });
        Check("qa-one");
        Check("qa-two");
        string Status(string id) => Get("/state")["sources"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == id)!["status"]!.GetValue<string>();
        Assert.Contains("couldn't be read", Status("qa-one"));
        Assert.Contains("Last checked", Status("qa-two"));
    }

    [Fact] // [AC-sources-9]
    public void QuestionConfirmedForOneSite()
    {
        Start();
        foreach (var site in new[] { "qa-one", "qa-two" }) Post("/qa/publish", new { site, slug = "lamp", name = Lamp, version = "2.0" });
        Post("/qa/mod", new { folder = Lamp, version = "1.0" });
        foreach (var site in new[] { "qa-one", "qa-two" }) Check(site);
        Assert.Equal(2, Mod()["view"]!["suggestions"]!.AsArray().Count);
        Post("/click", new { action = "confirm", folder = Lamp, source = "qa-two", key = "qa-two/lamp" });
        Assert.Equal("qa-two", Mod()["record"]!["source"]!.GetValue<string>());
        Assert.Equal("qa-two/lamp", Mod()["record"]!["confirmedKey"]!.GetValue<string>());
    }

    [Fact] // [AC-sources-10] [EDGE-sources-28]
    public void RealModsAndSites_403()
    {
        InstallReal();
        Start();
        foreach (var action in new[] { "update", "refuse", "ask-again", "accept-author", "confirm", "choose" })
            Assert.Equal("not-a-qa-mod", Refusal("/click", new { action, folder = Real, source = "qa-one", key = "x", mode = "Never" }, 403));
        foreach (var action in new[] { "check", "source-mode" })
            Assert.Equal("not-a-qa-site", Refusal("/click", new { action, source = "solona.art", mode = "Automatic" }, 403));
        Assert.Equal("not-a-qa-mod", Refusal("/qa/settings", new { folder = Real, collection = sim.A.Id, enabled = true }, 403));
        Assert.Equal("not-a-qa-mod", Refusal("/qa/place", new { folder = Real, name = Lamp }, 403));
        Assert.Equal("not-a-qa-mod", Refusal("/qa/fault", new { folder = Real, call = "add", times = 1 }, 403));
        Assert.Equal("not-a-qa-site", Refusal("/qa/mod", new { folder = Lamp, version = "1", website = "https://solona.art/mods/iris/" }, 403));
        Assert.Empty(sim.Writes);
    }

    [Theory] // [AC-sources-10] [EDGE-sources-50]
    [InlineData("Hebe QA /../Real")]
    [InlineData(@"Hebe QA x\..\Real")]
    [InlineData("Hebe QA x ")]
    [InlineData("Hebe QA x.")]
    [InlineData("Hebe QA x\n")]
    [InlineData("Real - by Someone")]
    public void PathOutOfTheFolder_Refused(string name)
    {
        InstallReal();
        Start();
        var before = Directory.GetFileSystemEntries(temp["."], "*", SearchOption.AllDirectories).Where(f => !f.Contains("config")).Order().ToList();
        Assert.Equal("bad-name", Refusal("/qa/mod", new { folder = name, version = "1" }, 400));
        Assert.Equal("bad-name", Refusal("/qa/mod", new { folder = Lamp, name, version = "1" }, 400));
        Assert.Equal(before, Directory.GetFileSystemEntries(temp["."], "*", SearchOption.AllDirectories).Where(f => !f.Contains("config")).Order());
    }

    [Fact] // [EDGE-sources-50]
    public void ExistingFolderAndBadSlug_Refused()
    {
        Directory.CreateDirectory(Path.Combine(Mods, Lamp));
        File.WriteAllText(Path.Combine(Mods, Lamp, "mine.txt"), "mine");
        Start();
        Assert.Equal("exists", Refusal("/qa/mod", new { folder = Lamp, version = "1" }, 409));
        Assert.Equal("bad-slug", Refusal("/qa/publish", new { site = "qa-one", slug = "../x", name = Lamp, version = "1" }, 400));
        Post("/qa/put-back", new { });
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Mods, Lamp, "mine.txt")));   // not in the ledger, so not the harness's
    }

    [Fact] // [EDGE-sources-51]
    public void RealModDue_409()
    {
        const string iris = "Iris - by Solona";
        var v2 = new PackBuilder { Name = iris, Website = "https://solona.art/mods/iris/", Version = "2.0.0" };
        feed["mods"]!.AsArray().Add(FeedTests.Mod("iris", "Iris", iris, "Solona", "2.0.0", PackBuilder.Sha(v2.Zip()), true, v2.Zip().Length));
        new PackBuilder { Name = iris, Website = "https://solona.art/mods/iris/" }.Folder(Path.Combine(Mods, iris));
        sim.Add(iris);
        Start().Run(20);   // the download isn't the pack, so the mod waits a day
        Assert.Equal(0, Get("/state")["realModsDue"]!.GetValue<int>());
        loggedIn = false;   // no check comes that would start it
        now = now.AddHours(25);
        Assert.Equal(1, Get("/state")["realModsDue"]!.GetValue<int>());
        foreach (var action in new[] { "check", "source-mode", "update", "confirm", "accept-author", "ask-again", "choose" })
            Assert.Equal("real-mods-due", Refusal("/click", new { action, source = "qa-one", folder = Lamp }, 409));
        Assert.Equal("real-mods-due", Refusal("/qa/mod", new { folder = Lamp, version = "1" }, 409));
        Assert.Equal("real-mods-due", Refusal("/qa/publish", new { site = "qa-one", slug = "lamp", name = Lamp, version = "1" }, 409));
    }

    [Fact] // [AC-sources-10]
    public void PutBack_LeavesNothing()
    {
        InstallReal();
        Start().MakeLamp();
        Post("/click", new { action = "source-mode", source = "qa-one", mode = "Automatic" });
        Post("/click", new { action = "pictures", show = false });
        Post("/qa/settings", new { folder = Lamp, collection = sim.A.Id, enabled = true, priority = 1 });
        Run(20);
        Directory.CreateDirectory(Path.Combine(Config, "pictures", "qa-one"));
        var answer = Post("/qa/put-back", new { });
        Assert.Empty(answer["left"]!.AsArray());
        Assert.Equal([Real], sim.Mods().Keys);
        Assert.False(Directory.Exists(Path.Combine(Mods, Lamp)));
        Assert.Empty(sim.A.Own);
        Assert.DoesNotContain(Lamp, sim.A.Stored.Keys);
        AssertClean();
    }

    private void AssertClean()
    {
        var saved = Configuration.Parse(File.ReadAllBytes(Path.Combine(Config, "hebe.json")));
        Assert.DoesNotContain(saved.Mods.Keys, k => k.StartsWith("Hebe QA"));
        Assert.Empty(saved.SourceModes);
        Assert.False(saved.HidePictures);
        Assert.False(Directory.Exists(Path.Combine(Config, "pictures", "qa-one")));
        Assert.False(File.Exists(Path.Combine(Config, "test-harness.ledger.json")));
    }

    [Fact] // [EDGE-sources-53]
    public void Unload_SavesWithoutATick()
    {
        Start().MakeLamp();
        Post("/click", new { action = "pictures", show = false });
        harness.Dispose();
        Assert.Empty(sim.Mods());
        AssertClean();
        Assert.False(File.Exists(Path.Combine(Config, Harness.SessionFile)));
    }

    [Fact] // [EDGE-sources-52]
    public void FailedDelete_IsLeft_AndRemovedAtTheNextStart()
    {
        Start().MakeLamp();
        using (File.Open(Path.Combine(Mods, Lamp, "meta.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(Lamp, Post("/qa/put-back", new { })["left"]![0]!["folder"]!.GetValue<string>());
        updater.Dispose();
        Start().Run(3);
        Assert.False(Directory.Exists(Path.Combine(Mods, Lamp)));
        AssertClean();
    }

    private string Ledger => Path.Combine(Config, "test-harness.ledger.json");

    [Fact] // [EDGE-sources-29]
    public void Leftovers_OnlyFromTheLedger()
    {
        InstallReal();
        new PackBuilder { Name = Lamp }.Folder(Path.Combine(Mods, Lamp));
        sim.Add(Lamp);
        File.WriteAllText(Ledger, System.Text.Json.JsonSerializer.Serialize(new { Root = Mods, Mods = new[] { Real, null, "Hebe QA /../" + Real, Lamp } }));
        Start();
        Assert.Equal([Real], sim.Mods().Keys);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Mods, Real, "a.txt")));
        Assert.False(File.Exists(Ledger));
    }

    [Fact] // [EDGE-sources-29]
    public void LeftoversOfAnotherModFolder_Stay()
    {
        new PackBuilder { Name = Lamp }.Folder(Path.Combine(Mods, Lamp));
        sim.Add(Lamp);
        File.WriteAllText(Ledger, System.Text.Json.JsonSerializer.Serialize(new { Root = @"X:\other", Mods = new[] { Lamp }, ShowPictures = false }));
        Start();
        Assert.True(store.Current.HidePictures);
        Assert.Equal("not-a-qa-mod", Refusal("/click", new { action = "choose", folder = Lamp, mode = "Never" }, 403));
        Assert.Equal("other-folder", Refusal("/qa/mod", new { folder = "Hebe QA Other", version = "1" }, 409));
        store.Current.HidePictures = false;
        Post("/qa/put-back", new { });
        Assert.True(store.Current.HidePictures);   // as it was when the clicks above began a session
        Assert.Equal([Lamp], sim.Mods().Keys);
        Assert.Contains(Lamp, File.ReadAllText(Ledger));
    }

    [Fact] // [EDGE-sources-30]
    public void DuringASwap_NothingIsPutBack()
    {
        Start().MakeLamp();
        Post("/click", new { action = "update", folder = Lamp });
        for (int i = 0; i < 400 && !Get("/state")["busy"]!.GetValue<bool>(); i++) { Frame(); now = now.AddMilliseconds(50); }
        Assert.Equal("busy", Refusal("/qa/put-back", new { }, 409));
        harness.Dispose();
        Assert.Contains(Lamp, File.ReadAllText(Ledger));
        updater.Dispose();
        Start().Run(30);
        Assert.Empty(sim.Mods());
        AssertClean();
    }

    [Fact] // [EDGE-sources-30]
    public void UnloadOffTheGameThread_LeftToTheNextStart()
    {
        Start().MakeLamp();
        gameThread = false;
        harness.Dispose();
        Assert.Equal([Lamp], sim.Mods().Keys);
        Assert.Contains(Lamp, File.ReadAllText(Ledger));
        gameThread = true;
    }

    [Fact] // [AC-sources-10]
    public void FailedSave_KeepsTheNames()
    {
        Start().MakeLamp();
        using (File.Open(Path.Combine(Config, "hebe.json"), FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read)) harness.Dispose();
        Assert.Contains(Lamp, File.ReadAllText(Ledger));
        updater.Dispose();
        Start();
        AssertClean();
    }

    [Fact] // [AC-sources-10]
    public void SettingsNotLoaded_NothingIsPutBack()
    {
        Start().MakeLamp();
        gameThread = false;   // a crash, as far as the harness goes
        harness.Dispose();
        updater.Dispose();
        gameThread = true;
        using (File.Open(Path.Combine(Config, "hebe.json"), FileMode.Open, FileAccess.Read, FileShare.None)) { Start(); harness.Dispose(); }
        Assert.Equal([Lamp], sim.Mods().Keys);
        Assert.Contains(Lamp, File.ReadAllText(Ledger));
    }

    [Fact] // [AC-sources-10]
    public void LockedLedger_NeverThrows()
    {
        Start().MakeLamp();
        using (File.Open(Ledger, FileMode.Open, FileAccess.Read, FileShare.None)) harness.Dispose();
        Assert.Contains("couldn't be removed", said[^1]);
    }

    [Fact] // [EDGE-sources-31]
    public void NoPenumbra_503()
    {
        Start().MakeLamp();
        sim.Usable = false;
        Assert.Equal("no-penumbra", Refusal("/qa/settings", new { folder = Lamp, collection = sim.A.Id, enabled = true }, 503));
        Assert.Equal("no-penumbra", Refusal("/qa/place", new { folder = Lamp, name = "Hebe QA Other" }, 503));
        Assert.Equal("no-penumbra", Refusal("/qa/mod", new { folder = "Hebe QA Other", version = "1" }, 503));
        Assert.Equal(503, Send(HttpMethod.Get, "/penumbra?folder=x").Status);
        Assert.False(Get("/health")["penumbra"]!.GetValue<bool>());
        sim.Usable = true;
    }

    [Fact] // [EDGE-sources-27]
    public async Task StalledClients_AreDropped()
    {
        using var server = new HarnessServer(_ => throw new IOException("no file"), "t", TimeSpan.FromMilliseconds(300));
        server.Start();
        var idle = Enumerable.Range(0, HarnessServer.MaxConnections).Select(_ => new TcpClient("127.0.0.1", server.Port)).ToList();
        using var r = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{server.Port}/");
        r.Headers.Authorization = new("Bearer", "t");
        using var answer = await http.SendAsync(r).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.InternalServerError, answer.StatusCode);   // also when the work fails on a file
        idle.ForEach(c => c.Dispose());
    }

    [Fact] // [AC-sources-3]
    public async Task QaSite_KeepsToTheContract()
    {
        using var site = new QaSite("qa-one", _ => true);
        var linked = new InstalledMod(Lamp, Lamp, "Hebe QA", "1.0", site.LinkOf("lamp"));
        Assert.IsType<MatchResult.None>(site.Match(linked, null));
        site.Publish("lamp", new QaPack(Lamp, "Hebe QA", "2.0", "", []), true, true);
        await site.Refresh(default);
        var offer = Assert.IsType<MatchResult.Found>(site.Match(linked, null)).Offer;
        Assert.True(SourceId.IsValid(site.Id) && !site.Recognises("https://example.com/") && !site.Recognises(null));
        Assert.Equal((site.Id, "qa-one/lamp", site.Id), (offer.Source, offer.Key, offer.Picture!.Source));
        foreach (var address in new[] { offer.Page!, offer.Picture.Address }) Assert.True(HttpFetcher.IsSafe(new Uri(address), ["qa-one.invalid"]), address);
        Assert.Equal(UpdateMode.NotifyOnly, ((IUpdateSource)site).DefaultMode);
    }

    public void Dispose()
    {
        harness?.Dispose();
        updater?.Dispose();
        pictures?.Dispose();
        http.Dispose();
        temp.Dispose();
    }
}

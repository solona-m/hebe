using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hebe.Core;
using Hebe.Gui;
using Hebe.Penumbra;
using Hebe.Settings;
using Hebe.Updates;

namespace Hebe.TestHarness;

/// <summary>What the harness needs of the game and of Penumbra beyond what Hebe itself uses.</summary>
internal sealed record HarnessGame(Func<bool> LoggedIn, Action<string> OpenMod, Action OpenSettings, Action<string> DeleteMod, Func<Task<byte[]>> Screenshot, Func<bool> OnGameThread, Action<string> Say);

/// <summary>Lets a test client on this computer press Hebe's buttons and read its state (ADR 0006). Never acts on a mod it didn't make.</summary>
internal sealed class Harness : IDisposable
{
    public const string Marker = "test-harness.autostart", SessionFile = "test-harness.json";

    private readonly string folder, session = Guid.NewGuid().ToString("N");
    private readonly List<QaSite> qaSites = [];
    private readonly Ring<string> log = new();
    private readonly Ring<Notice> notices = new();
    private readonly GameThread gameThread;
    private FaultyPenumbra penumbra = null!;
    private QaMods qa = null!;
    private Updater updater = null!;
    private SettingsStore store = null!;
    private Pictures pictures = null!;
    private HarnessGame game = null!;
    private HarnessServer? server;
    private DateTime nextLeftovers;

    private Harness(string folder, bool withSites, TimeSpan? gameLimit)
    {
        this.folder = folder;
        gameThread = new GameThread(gameLimit);
        if (withSites) foreach (var id in new[] { "qa-one", "qa-two" }) qaSites.Add(new QaSite(id, f => qa?.Has(f) == true));
    }

    /// <summary>Null unless this is a dev plugin and the marker exists. "no-sites" in the marker leaves the QA sites out.</summary>
    public static Harness? Open(string folder, bool isDev, TimeSpan? gameLimit = null)
    {
        string marker = Path.Combine(folder, Marker);
        return isDev && File.Exists(marker) ? new Harness(folder, File.ReadAllText(marker).Trim() != "no-sites", gameLimit) : null;
    }

    public IReadOnlyList<IUpdateSource> Sites => qaSites;
    public IPenumbra Wrap(IPenumbra real) => penumbra = new FaultyPenumbra(real);
    public INotices Wrap(INotices real) => new RecordedNotices(real, notices);
    public void Log(string line) => log.Add(line);

    public void Start(Updater updater, SettingsStore store, Pictures pictures, HarnessGame game)
    {
        (this.updater, this.store, this.pictures, this.game) = (updater, store, pictures, game);
        qa = new QaMods(folder, penumbra, game.DeleteMod);
        string token = HarnessServer.NewToken();
        server = new HarnessServer(Handle, token);
        server.Start();
        string file = Path.Combine(folder, SessionFile);
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(new { port = server.Port, token, pid = Environment.ProcessId, mvid = Mvid, session, startedUtc = DateTime.UtcNow }));
        File.Move(file + ".new", file, true);
        Log("The test harness is on.");
    }

    private static string Mvid => typeof(Harness).Module.ModuleVersionId.ToString();

    /// <summary>Every frame, after the updater.</summary>
    public void Tick()
    {
        gameThread.Tick();
        if (!qa.Leftovers || DateTime.UtcNow < nextLeftovers || !penumbra.Usable || NotReady != null) return;
        nextLeftovers = DateTime.UtcNow.AddSeconds(10);
        TryPutBack();
    }

    /// <summary>Before the updater goes. What can't be put back now is left to the next start.</summary>
    public void Dispose()
    {
        server?.Dispose();
        try { File.Delete(Path.Combine(folder, SessionFile)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (qa == null) return;
        if (!game.OnGameThread() || NotReady != null) game.Say("Test harness: its mods are removed at the next start.");
        else TryPutBack();
    }

    /// <summary>Why nothing may be put back now.</summary>
    private string? NotReady => updater.Snapshot() switch { { Busy: true } => "busy", { Loaded: true, Recovered: true } => null, _ => "not-ready" };

    /// <summary>Never throws: the plugin's own clean-up comes after it.</summary>
    private void TryPutBack()
    {
        try { game.Say("Test harness, put back: " + JsonSerializer.Serialize(PutBack())); }
        catch (Exception e) when (e is not OutOfMemoryException) { game.Say($"Test harness: its mods couldn't be removed. {e.Message}"); }
    }

    private object PutBack()
    {
        var (removed, left) = qa.PutBack(store, qaSites.Select(s => s.Id).ToList());
        foreach (var s in qaSites) s.Clear();
        penumbra.Clear();
        return new { removed, left = left.Select(l => new { folder = l.Folder, why = l.Why }) };
    }

    // ---- routes

    internal async Task<Response> Handle(Request r)
    {
        if (r is { Method: "GET", Path: "/screenshot" })
            return new Response(200, "image/png", await (await gameThread.Run(game.Screenshot).ConfigureAwait(false)).ConfigureAwait(false));
        Func<object> work = (r.Method, r.Path) switch
        {
            ("GET", "/health") => Health,
            ("GET", "/state") => () => State(r.Query.GetValueOrDefault("folder")),
            ("GET", "/log") => () => log.Since(Since(r)) is var (next, lines) ? new { next, lines = lines.Select(l => new { seq = l.Seq, text = l.Item }) } : null!,
            ("GET", "/notices") => () => notices.Since(Since(r)) is var (next, all) ? new { next, notices = all.Select(n => new { seq = n.Seq, n.Item.Kind, n.Item.Text, n.Item.Folders }) } : null!,
            ("GET", "/penumbra") => () => InPenumbra(r.Query.GetValueOrDefault("folder") ?? throw Missing("folder")),
            ("POST", "/click") => Changing(Body<Click>(r), Press),
            ("POST", "/qa/site") => Changing(Body<SiteBody>(r), SetSite),
            ("POST", "/qa/publish") => Changing(Body<PublishBody>(r), Publish),
            ("POST", "/qa/mod") => Changing(Body<ModBody>(r), Create),
            ("POST", "/qa/settings") => Changing(Body<SettingsBody>(r), SetSettings),
            ("POST", "/qa/place") => Changing(Body<PlaceBody>(r), SetPlace),
            ("POST", "/qa/fault") => Changing(Body<FaultBody>(r), Fault),
            ("POST", "/qa/put-back") => () =>
NotReady is { } why ? throw new Refused(409, why, "a mod is being swapped, or Hebe is still starting") : PutBack(),
            _ => throw new Refused(404, "no-route", "there is no such route"),
        };
        return Response.Json(await gameThread.Run(work).ConfigureAwait(false));
    }

    private sealed record Click(string? Action, string? Folder, string? Source, string? Key, UpdateMode? Mode, bool? Show);
    private sealed record SiteBody(string? Site, bool Down, bool NewerSchema);
    private sealed record PublishBody(string? Site, string? Slug, string? Name, string? Author, string? Version, QaGroup[]? Groups, bool Picture, bool Auto = true);
    private sealed record ModBody(string? Folder, string? Name, string? Author, string? Version, string? Website, QaGroup[]? Groups);
    private sealed record SettingsBody(string? Folder, Guid Collection, bool Enabled, int Priority, Dictionary<string, string[]>? Options);
    private sealed record PlaceBody(string? Folder, string? Name);
    private sealed record FaultBody(string? Folder, string? Call, int Times);

    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, Converters = { new JsonStringEnumConverter(allowIntegerValues: false) } };

    private static T Body<T>(Request r) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(r.Body, Strict) ?? throw new JsonException("no body"); }
        catch (JsonException e) { throw new Refused(400, "bad-json", e.Message); }
    }

    private static Refused Missing(string name) => new(400, "missing", $"{name} is needed");
    private static long Since(Request r) => long.TryParse(r.Query.GetValueOrDefault("since"), out long n) ? n : 0;

    /// <summary>A request that changes something: refused while leftovers wait, and remembered so that it can be put back.</summary>
    private Func<object> Changing<T>(T body, Func<T, object> work) => () =>
    {
        if (qa.Leftovers) throw new Refused(409, "leftovers", "an earlier session's mods are still being removed");
        if (!store.Loaded) throw new Refused(409, "not-ready", "Hebe's settings aren't loaded");
        qa.Begin(!store.Current.HidePictures);
        return work(body);
    };

    private string QaMod(string? folder) => folder is null ? throw Missing("folder") : qa.Has(folder) ? folder : throw new Refused(403, "not-a-qa-mod", "the harness only touches mods it made");
    private QaSite Site(string? id) => id is null ? throw Missing("site") : qaSites.Find(s => s.Id == id) ?? throw new Refused(403, "not-a-qa-site", "the harness only touches qa-one and qa-two");
    private static string Named(string? name) => name is null ? throw Missing("name") : QaMods.IsQaName(name) ? name : throw new Refused(400, "bad-name", "a QA name is 'Hebe QA ' and up to 60 letters, digits, spaces, '_' or '-'");

    /// <summary>A new mod makes Hebe decide for every mod: not while a real one would start by itself.</summary>
    private void NoRealModsDue()
    {
        int due = updater.Snapshot().Due.Count(f => !qa.Has(f));
        if (due > 0) throw new Refused(409, "real-mods-due", $"{due} real mods would update by themselves now; wait, or reload the plugin");
    }

    /// <summary>For everything that asks Penumbra.</summary>
    private FaultyPenumbra Live => penumbra.Usable ? penumbra : throw new Refused(503, "no-penumbra", "Penumbra isn't running");

    private static object Queued => new { queued = true };

    // ---- reading

    private object Health() => new { version = typeof(Harness).Assembly.GetName().Version!.ToString(), mvid = Mvid, pid = Environment.ProcessId, session, loggedIn = game.LoggedIn(), penumbra = penumbra.Usable };

    private object State(string? folder)
    {
        var s = updater.Snapshot();
        return new
        {
            s.Loaded, s.Recovered, s.Busy, s.Sources, s.Jobs,
            showPictures = !store.Current.HidePictures,
            settings = updater.Settings,
            realModsDue = s.Due.Count(f => !qa.Has(f)),
            leftovers = qa.Leftovers,
            verdicts = s.Mods.GroupBy(m => m.Decision.Verdict.ToString()).ToDictionary(g => g.Key, g => g.Count()),
            mods = s.Mods.Where(m => folder != null ? m.Mod.Folder == folder : qa.Has(m.Mod.Folder)).Select(m => new
            {
                m.Mod.Folder, m.Mod.Version, m.Decision.Verdict, m.Decision.Source, m.Problem,
                view = updater.ViewOf(m.Mod.Folder),
                record = store.Mod(m.Mod.Folder),
                picture = updater.PictureOf(m.Mod.Folder) is { } p ? new { p.Source, p.Slug, state = pictures.Peek(p)?.State, path = pictures.Peek(p)?.Path } : null,
            }).ToList(),
            qa = new { mods = qa.Mods, sites = qaSites.Select(q => new { q.Id, q.Down, q.NewerSchema }) },
        };
    }

    private object InPenumbra(string folder)
    {
        if (!Live.Mods().TryGetValue(folder, out var name)) return new { listed = false };
        var meta = PackMeta.OfFolder(Path.Combine(penumbra.ModRoot()!, folder));
        return new
        {
            listed = true, name, meta?.Version, meta?.Website, place = penumbra.ListPlace(folder),
            collections = penumbra.Collections().Select(c => new { id = c, own = penumbra.OwnSettings(c, folder) }).ToList(),
        };
    }

    // ---- the player's clicks

    private object Press(Click c)
    {
        if (c.Action is not ("open" or "open-settings" or "pictures" or "refuse")) NoRealModsDue();
        switch (c.Action)
        {
            case "open": game.OpenMod(c.Folder ?? throw Missing("folder")); break;
            case "open-settings": game.OpenSettings(); break;
            case "pictures": updater.ShowPictures(c.Show ?? throw Missing("show")); break;
            case "check": updater.CheckNow(Site(c.Source).Id); break;
            case "source-mode":
                if (c.Mode is not (UpdateMode.Automatic or UpdateMode.NotifyOnly)) throw new Refused(400, "bad-mode", "Automatic or NotifyOnly");
                updater.ChooseForSource(Site(c.Source).Id, c.Mode.Value);
                break;
            case "update": updater.Update(QaMod(c.Folder)); break;
            case "confirm": updater.Confirm(QaMod(c.Folder), Site(c.Source).Id, c.Key ?? throw Missing("key")); break;
            case "refuse": updater.Refuse(QaMod(c.Folder), Shown(c).Source); break;
            case "ask-again": updater.AskAgain(QaMod(c.Folder)); break;
            case "accept-author": updater.AcceptAuthor(QaMod(c.Folder), Site(Shown(c).Source).Id); break;
            case "choose": updater.Choose(QaMod(c.Folder), c.Mode); break;
            default: throw new Refused(400, "bad-action", "there is no such action");
        }
        return Queued;
    }

    /// <summary>The page of the mod, whose buttons say which site they are about.</summary>
    private ModView Shown(Click c) => updater.ViewOf(QaMod(c.Folder)) ?? throw new Refused(409, "no-page", "Hebe shows nothing on that mod's page");

    // ---- QA sites and mods

    private object SetSite(SiteBody b)
    {
        var site = Site(b.Site);
        (site.Down, site.NewerSchema) = (b.Down, b.NewerSchema);
        return new { site.Id, site.Down, site.NewerSchema };
    }

    private object Publish(PublishBody b)
    {
        var site = Site(b.Site);
        if (b.Slug is null || !QaSite.IsSlug(b.Slug)) throw new Refused(400, "bad-slug", "a slug is up to 100 small letters, digits and '-'");
        NoRealModsDue();
        return new { link = site.Publish(b.Slug, new QaPack(Named(b.Name), b.Author ?? "Hebe QA", b.Version ?? throw Missing("version"), "", Groups(b.Groups)), b.Picture, b.Auto) };
    }

    private object Create(ModBody b)
    {
        string folder = Named(b.Folder);
        if (!string.IsNullOrEmpty(b.Website) && !qaSites.Exists(s => s.Recognises(b.Website))) throw new Refused(403, "not-a-qa-site", "the website must be a QA site's link, or empty");
        NoRealModsDue();
        qa.Create(folder, new QaPack(Named(b.Name ?? folder), b.Author ?? "Hebe QA", b.Version ?? throw Missing("version"), b.Website ?? "", Groups(b.Groups)));
        return new { folder };
    }

    private static QaGroup[] Groups(QaGroup[]? groups) =>
        groups is null ? [] : groups.All(g => g is { Name.Length: > 0, Type: "Single" or "Multi", Options.Length: > 0 } && g.Options.All(o => o is { Length: > 0 })) ? groups : throw new Refused(400, "bad-group", "a group needs a name, a type (Single or Multi) and named options");

    private object SetSettings(SettingsBody b)
    {
        string folder = QaMod(b.Folder);
        if (!Live.Collections().Contains(b.Collection)) throw new Refused(404, "no-collection", "there is no such collection");
        penumbra.SetEnabled(b.Collection, folder, b.Enabled);
        penumbra.SetPriority(b.Collection, folder, b.Priority);
        foreach (var (group, options) in b.Options ?? []) penumbra.SetOptions(b.Collection, folder, group, options);
        return new { own = penumbra.OwnSettings(b.Collection, folder) };
    }

    private object SetPlace(PlaceBody b)
    {
        string folder = QaMod(b.Folder), name = Named(b.Name), place = Live.ListPlace(folder);
        string to = place[..(place.LastIndexOf('/') + 1)] + name;
        return penumbra.SetListPlace(folder, to) ? new { place = to } : throw new Refused(409, "refused", "Penumbra refused the name");
    }

    private object Fault(FaultBody b)
    {
        if (b.Call != "add" || b.Times is < 0 or > 10) throw new Refused(400, "bad-fault", "call is add, times 0 to 10");
        penumbra.SkipAdds(QaMod(b.Folder), b.Times);
        return Queued;
    }
}

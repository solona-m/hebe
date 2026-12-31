using System.Collections.Concurrent;
using Hebe.Core;
using Hebe.Penumbra;
using Hebe.Settings;

namespace Hebe.Updates;

/// <summary>Where the updater works. Tests replace the clock, the background and the game.</summary>
public sealed record UpdaterEnvironment(Func<DateTime> Now, Func<Func<Task>, Task> Background, Func<bool> LoggedIn, Func<string?> WhyNotNow,
                                        Func<string, long> FreeSpace, Action<string> Log);

/// <summary>
/// Runs the steps in order: read the mods, read the sites' lists, decide, download one at a time, and hand each finished pack to
/// <see cref="ModSwap"/> at a safe moment. <see cref="Tick"/> runs on the game thread every frame; background work and
/// clicks come back through a queue, so nothing here needs a lock.
/// </summary>
public sealed class Updater : IDisposable
{
    private static readonly TimeSpan Day = TimeSpan.FromHours(24), Minute = TimeSpan.FromMinutes(1);

    private const string CantRead = "Hebe can't read its own settings, so updates wait. Close any program that has them open. Hebe keeps trying.";
    private const string CantWrite = "Hebe can't write to its own settings folder, so updates wait. Close any program that has it open. Hebe keeps trying.";

    private enum Stage { Queued, Downloading, Ready, Swapping }

    private sealed class Job(InstalledMod mod, Offer offer, bool asked)
    {
        public InstalledMod Mod = mod;
        public Offer Offer = offer;
        /// <summary>The player pressed the button: it doesn't wait for other plugins' temporary settings.</summary>
        public bool Asked = asked;
        /// <summary>For a copy from Heliosphere: the losses the player saw before pressing the button, and the new pack's groups.</summary>
        public IReadOnlyList<LostChoice> Agreed = [];
        public List<ModGroup> Groups = [];
        public Stage Stage;
        public double Progress;
        public PackMeta? Pack;
        public string? Waiting;
        public bool Blocked;
        /// <summary>The button may end this wait.</summary>
        public bool Skippable;
        /// <summary>What the player was told holds it up.</summary>
        public string? HeldUp;
        public int Refusals;
        public DateTime NextTry;
        public readonly CancellationTokenSource Stop = new();
    }

    private readonly IPenumbra penumbra;
    private readonly UpdateSources sources;
    private readonly SettingsStore store;
    private readonly ModSwap swap;
    private readonly INotices notices;
    private readonly UpdaterEnvironment env;
    private readonly InstalledMods reader;
    private readonly SourceChecks checks;
    private readonly CancellationTokenSource closing = new();
    private readonly ConcurrentQueue<Action> inbox = new();
    private readonly List<Job> jobs = [];
    private readonly Dictionary<string, UpdateProblem> problems = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> notBefore = new(StringComparer.Ordinal);
    private readonly HashSet<(string, string, string)> announced = [];
    private readonly List<(string, string)> updated = [];
    private readonly List<(string Site, string Folder, string Name)> moved = [];
    private readonly DateTime started;
    private Configuration config => store.Current;

    private Workspace? space;
    private Dictionary<string, InstalledMod> mods = new(StringComparer.Ordinal);
    private bool recovered, scanWanted, scanning, cleaning, cleanWanted, trashWanted, emptying, viewsWanted = true, saidNoPenumbra, saidCantRead;
    private DateTime nextViews, nextRecover;
    private volatile IReadOnlyDictionary<string, ModView> views = new Dictionary<string, ModView>();
    private volatile IReadOnlyDictionary<string, Picture> pictures = new Dictionary<string, Picture>();
    private volatile SettingsView settings = SettingsView.Empty;

    public Updater(IPenumbra penumbra, UpdateSources sources, SettingsStore store, ModSwap swap, INotices notices, UpdaterEnvironment env)
    {
        (this.penumbra, this.sources, this.store, this.swap, this.notices, this.env) = (penumbra, sources, store, swap, notices, env);
        reader = new InstalledMods(sources);
        checks = new SourceChecks(sources, env.Now);
        started = env.Now();
        swap.Installed += OnInstalled;
        swap.Undone += OnUndone;
        swap.Discarded += () => trashWanted = true;
        swap.Stuck += (f, why) => notices.Problem(why == UpdateProblem.FolderInUse
            ? $"{ModViews.NameOf(mods, f)}: its folder is in use, so the update can't finish yet. Close any window or program that has it open. Hebe keeps trying."
            : CantWrite, f.Length > 0 ? f : null);
        swap.Abandoned += r =>
        {
            // Heliosphere put its copy back, during the move or after it: doing it again would only go round in circles
            if (r.HeliosphereId is { } id) store.EditCopy(id).Moved = true;
            if (jobs.Find(j => j.Mod.Folder == r.Folder) is { } job) Remove(job);
            scanWanted = true;
        };
    }

    // ---- read by the drawing code, any time

    public ModView? ViewOf(string folder) => views.TryGetValue(folder, out var v) ? v : null;
    /// <summary>Null while pictures are turned off, too.</summary>
    public Picture? PictureOf(string folder) => pictures.TryGetValue(folder, out var p) ? p : null;
    public SettingsView Settings => settings;

    // ---- clicks and Penumbra's events: only queued here

    public void Update(string folder) => Post(() => Ask(folder));
    /// <param name="shown">The losses the page named when the button was pressed.</param>
    public void Move(string folder, IReadOnlyList<LostChoice> shown) => Post(() => Ask(folder, shown));
    public void AcceptAuthor(string folder, string site) => Post(() => { store.Edit(folder, site).AuthorAccepted = true; Changed(folder); });
    public void Confirm(string folder, string site, string key) => Post(() => { store.Edit(folder, site).ConfirmedKey = key; Changed(folder); });
    /// <param name="site">The site the page asked about; empty when it named several.</param>
    public void Refuse(string folder, string site) => Post(() =>
    {
        (site.Length > 0 ? store.Edit(folder, site) : store.Edit(folder)).Refused = true;
        Drop(folder);
        Changed(folder);
    });
    public void AskAgain(string folder) => Post(() => { store.Edit(folder).Refused = false; Changed(folder); });
    public void Choose(string folder, UpdateMode? mode) => Post(() =>
    {
        if (mods.TryGetValue(folder, out var mod) && mod.Heliosphere is { } copy)
        {
            // the choice is for the mod, so it counts for every folder that holds it
            store.EditCopy(copy.Id).Choice = mode;
            var same = mods.Values.Where(m => m.Heliosphere?.Id == copy.Id).ToList();
            foreach (var m in same)
            {
                if (config.Mods.TryGetValue(m.Folder, out var older)) older.Choice = null;
                if (mode == UpdateMode.Never) Drop(m.Folder);
                DropUnasked(j => j.Mod.Folder == m.Folder);
            }
            Decide(same);
            return;
        }
        store.Edit(folder).Choice = mode;
        DropUnasked(j => j.Mod.Folder == folder);
        Changed(folder);
    });
    public void ChooseForSource(string site, UpdateMode mode) => Post(() =>
    {
        config.SourceModes[site] = mode;
        DropUnasked(j => j.Offer.Source == site);
        store.Changed();
        Decide(mods.Values, site);
    });
    public void ShowPictures(bool show) => Post(() => { config.HidePictures = !show; store.Changed(); viewsWanted = true; });
    /// <param name="only">Null asks every site.</param>
    public void CheckNow(string? only = null) => Post(() => { foreach (var s in sources.All) if (only == null || s.Id == only) checks.AskNow(s.Id); });

    /// <summary>Hebe's own swap also makes Penumbra say a mod was deleted and added: those are not the player's doing.</summary>
    public void ModDeleted(string folder)
    {
        if (swap.Touching == folder) return;
        Post(() =>
        {
            Drop(folder);
            if (config.Mods.TryGetValue(folder, out var r))
            {
                if (r.Choice == null) config.Mods.Remove(folder); else config.Mods[folder] = new ModRecord { Choice = r.Choice };
                store.Changed();
            }
            problems.Remove(folder);
            notBefore.Remove(folder);
            scanWanted = true;
        });
    }

    public void ModAdded(string folder)
    {
        if (swap.Touching != folder) Post(() => scanWanted = true);
    }

    public void ModMoved(string from, string to) => Post(() =>
    {
        Drop(from);
        if (config.Mods.Remove(from, out var r)) { config.Mods[to] = r; store.Changed(); }
        scanWanted = true;
    });

    // ---- every frame

    public void Tick()
    {
        if (!store.Loaded && !Load()) return;
        while (inbox.TryDequeue(out var action)) action();
        if (!recovered && env.Now() >= nextRecover)
        {
            recovered = swap.Recover();
            nextRecover = env.Now() + TimeSpan.FromSeconds(1);
        }
        bool busy = swap.Busy;
        swap.Tick();
        if (busy && !swap.Busy) cleanWanted = true;
        if (penumbra.Usable && recovered) Work();
        else if (!penumbra.Usable && !saidNoPenumbra && env.Now() - started > Minute)
        {
            saidNoPenumbra = true;
            notices.Problem("Hebe needs Penumbra, up to date and turned on, to update your mods.", null);
        }
        Announce();
        store.Tick();
        if (viewsWanted || ((jobs.Count > 0 || !settings.CanCheck) && env.Now() >= nextViews)) MakeViews();
    }

    /// <summary>Until the settings are loaded nothing happens; clicks stay queued and count afterwards.</summary>
    private bool Load()
    {
        store.Tick();
        if (store.Loaded) return true;
        if (settings.Status.Length == 0) settings = SettingsView.Empty with { Status = "Hebe can't read its settings right now. It keeps trying." };
        if (!saidCantRead && env.Now() - started > Minute)
        {
            saidCantRead = true;
            notices.Problem(CantRead, null);
        }
        return false;
    }

    private void Work()
    {
        string? root;
        try { root = penumbra.ModRoot(); }
        catch (Exception e) when (e is not OutOfMemoryException) { env.Log($"Penumbra: {e.Message}"); return; }
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
        if (space?.ModRoot != root)
        {
            foreach (var j in jobs.ToList()) Remove(j);
            space = new Workspace(root);
            mods = new(StringComparer.Ordinal);
            scanWanted = cleanWanted = true;
        }
        if (scanWanted && !scanning) Scan(space);
        if (trashWanted && !emptying && !cleaning) EmptyTrash(space);
        if (cleanWanted && !cleaning && !emptying && !swap.Busy && jobs.All(j => j.Stage == Stage.Queued)) Clean(space);
        if (env.LoggedIn()) foreach (var site in checks.Due) Check(site);
        StartDownload(space);
        StartSwap(space);
    }

    private void Scan(Workspace ws)
    {
        List<string> folders;
        try { folders = penumbra.Mods().Keys.ToList(); }
        catch (Exception e) when (e is not OutOfMemoryException) { env.Log($"Penumbra: {e.Message}"); return; }
        (scanWanted, scanning) = (false, true);
        Run(() =>
        {
            var found = reader.Read(ws.ModRoot, folders);
            Post(() =>
            {
                scanning = false;
                if (space != ws) return;
                // a mod that is no longer what it was gets another try now
                foreach (var f in notBefore.Keys.Where(f => mods.TryGetValue(f, out var was) && (!found.TryGetValue(f, out var now) || now != was)).ToList()) notBefore.Remove(f);
                mods = found;
                foreach (var j in jobs.Where(j => j.Stage != Stage.Swapping && (!mods.TryGetValue(j.Mod.Folder, out var now) || now.Heliosphere != j.Mod.Heliosphere)).ToList()) Remove(j);
                Decide(mods.Values);
            });
            return Task.CompletedTask;
        }, () => scanning = false);
    }

    private void Check(IUpdateSource site)
    {
        checks.Started(site.Id);
        viewsWanted = true;
        Run(async () =>
        {
            string result = "Last checked {0}.";
            try { await site.Refresh(closing.Token).ConfigureAwait(false); }
            catch (NewerSchemaException) { result = $"Hebe needs an update to read {site.DisplayName}'s list."; }
            catch (Exception e) when (e is UpdateException or InvalidDataException or IOException)
            {
                env.Log($"{site.DisplayName}: {e.Message}");
                result = $"{site.DisplayName}'s list couldn't be read {{0}}. Hebe tries again later.";
            }
            Post(() =>
            {
                checks.Ended(site.Id, string.Format(result, "at " + env.Now().ToLocalTime().ToString("HH:mm")));
                Decide(mods.Values, site.Id);
            });
        }, () => checks.Failed(site.Id));
    }

    // ---- deciding

    private Decision Of(InstalledMod mod) => UpdateRules.Decide(new RuleInput(
        mod, sources.Match(mod, store.Mod(mod.Folder)), store.Mod(mod.Folder), CopyRecord(mod), Modes, jobs.Exists(j => j.Mod.Folder == mod.Folder), env.Now()));

    private HeliosphereRecord? CopyRecord(InstalledMod mod) => mod.Heliosphere is { } copy ? config.Heliosphere.GetValueOrDefault(copy.Id) : null;

    private UpdateMode ModeOf(IUpdateSource site) => config.SourceModes.TryGetValue(site.Id, out var m) && m != UpdateMode.Never ? m : site.DefaultMode;
    private Dictionary<string, UpdateMode> Modes => sources.All.ToDictionary(s => s.Id, ModeOf);

    /// <param name="only">News from one site changes nothing about another's mods.</param>
    private void Decide(IEnumerable<InstalledMod> which, string? only = null)
    {
        var news = new List<(string, string)>();
        foreach (var mod in which.ToList())
        {
            var d = Of(mod);
            if (only != null && (d.Source ?? mod.Heliosphere?.Source) != only) continue;
            if (d.Drop == JobDrop.All) Drop(mod.Folder);
            else if (d.Drop == JobDrop.Unasked) DropUnasked(j => j.Mod.Folder == mod.Folder);
            if (d.Remember)
            {
                var r = store.Edit(mod.Folder, d.Offer!.Source);
                (r.BaselineSha, r.BaselineKey) = (d.Offer.Sha256, d.Offer.Key);
            }
            if (d.StartsByItself) Enqueue(mod, d.Offer!, false);
            else if (d.Announces && announced.Add((mod.Folder, d.Offer!.Source, d.Offer.Sha256))) news.Add((mod.Folder, ModViews.Shown(d.Offer, mod)));
        }
        if (news.Count > 0) notices.Available(news);
        viewsWanted = true;
    }

    private void Hold(Job job, IReadOnlyList<LostChoice> missing)
    {
        var copy = job.Mod.Heliosphere!;
        var held = store.EditCopy(copy.Id).Held;
        foreach (var old in held.Where(h => h.Value.Pack != job.Offer.Sha256).Select(h => h.Key).ToList()) held.Remove(old);
        held[copy.MarkerSha] = new HeldMove { Pack = job.Offer.Sha256, Missing = missing.ToList() };
        problems.Remove(job.Mod.Folder);
        Remove(job);
    }

    private void Ask(string folder, IReadOnlyList<LostChoice>? agreed = null)
    {
        if (jobs.Find(j => j.Mod.Folder == folder) is { } job)
        {
            job.Asked = true;
            job.Agreed = agreed ?? job.Agreed;
            if (job.Skippable) job.NextTry = default;
            return;
        }
        if (mods.TryGetValue(folder, out var mod) && Of(mod) is { MayStart: true, Offer: { } offer }) Enqueue(mod, offer, true, agreed);
    }

    private void Enqueue(InstalledMod mod, Offer offer, bool asked, IReadOnlyList<LostChoice>? agreed = null)
    {
        if (!asked && notBefore.TryGetValue(mod.Folder, out var t) && env.Now() < t) return;
        if (jobs.Find(j => j.Mod.Folder == mod.Folder) is { } job)
        {
            if ((job.Offer.Sha256 == offer.Sha256 && job.Offer.Source == offer.Source) || job.Stage == Stage.Swapping) return;
            asked |= job.Asked;
            agreed ??= job.Agreed;
            Remove(job);   // a newer pack came out meanwhile
        }
        problems.Remove(mod.Folder);
        jobs.Add(new Job(mod, offer, asked) { Agreed = agreed ?? [] });
        viewsWanted = true;
    }

    // ---- downloading

    /// <summary>One at a time, and none while a finished pack waits its turn, unless that one is held up by something else.</summary>
    private void StartDownload(Workspace ws)
    {
        if (cleaning || jobs.Any(j => j.Stage is Stage.Downloading or Stage.Swapping || (j.Stage == Stage.Ready && !j.Blocked))) return;
        if (jobs.Find(j => j.Stage == Stage.Queued) is not { } job) return;
        job.Stage = Stage.Downloading;
        viewsWanted = true;
        var unpacker = new PackUnpacker(_ => env.FreeSpace(ws.ModRoot), penumbra.Supports);
        var stop = job.Stop.Token;
        Run(async () =>
        {
            string folder = job.Mod.Folder, file = ws.Tmp(folder) + ".pmp";
            PackMeta? pack = null;
            List<ModGroup> groups = [];
            UpdateProblem? problem = null;
            try
            {
                ws.Create();
                if (!ws.ToTrash(ws.Tmp(folder)) || !ws.ToTrash(ws.New(folder))) throw new UpdateException(UpdateProblem.Disk, "leftovers are in use");
                if (env.FreeSpace(ws.ModRoot) < job.Offer.Size) throw new UpdateException(UpdateProblem.NoSpace);
                await sources.Of(job.Offer.Source)!.Download(job.Offer, file, new Reporter(p => job.Progress = p), stop).ConfigureAwait(false);
                pack = unpacker.Unpack(file, ws.Tmp(folder), stop);
                File.Delete(file);
                if (job.Mod.Heliosphere != null)
                {
                    // matched by name alone, so the pack itself must lead back to the same mod; and the player must be told of every loss
                    if (sources.Match(new InstalledMod(folder, pack.Name, pack.Author, pack.Version, pack.Website), null) is not MatchResult.Found same || same.Offer.Key != job.Offer.Key || same.Offer.Source != job.Offer.Source)
                        throw new UpdateException(UpdateProblem.BadPack, "it leads to another mod");
                    groups = ModGroups.OfPack(ws.Tmp(folder)) ?? throw new UpdateException(UpdateProblem.BadPack, "its options can't be read");
                }
                // proves nothing (a virus scanner, say) holds the new files, while the installed mod is still untouched
                if (!Workspace.Move(ws.Tmp(folder), ws.New(folder))) throw new UpdateException(UpdateProblem.Disk, "the unpacked files are in use");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception e) when (e is UpdateException or IOException or UnauthorizedAccessException)
            {
                problem = (e as UpdateException)?.Problem ?? UpdateProblem.Disk;
                env.Log($"{folder}: {e.Message}");
            }
            Post(() =>
            {
                if (!jobs.Contains(job)) { cleanWanted = true; return; }
                if (problem is { } p) Fail(job, p);
                else if (pack == null) Remove(job);
                else (job.Pack, job.Groups, job.Stage) = (pack, groups, Stage.Ready);
                viewsWanted = true;
            });
        }, () => Remove(job));
    }

    private sealed class Reporter(Action<double> report) : IProgress<double> { public void Report(double value) => report(value); }

    private void Fail(Job job, UpdateProblem problem)
    {
        string folder = job.Mod.Folder;
        if (job.Mod.Heliosphere != null && problem is UpdateProblem.BadPack or UpdateProblem.UnsafePack or UpdateProblem.PenumbraRefused) { Hold(job, []); return; }
        problems[folder] = problem;
        if (UpdateProblems.IsAboutTheFile(problem))
        {
            var r = store.Edit(folder, job.Offer.Source);
            (r.TriedSha, r.TriedAt) = (job.Offer.Sha256, env.Now());
        }
        else notBefore[folder] = checks.NextOf(job.Offer.Source);
        Remove(job);
    }

    // ---- swapping

    private void StartSwap(Workspace ws)
    {
        if (swap.Busy) return;
        var why = env.WhyNotNow();
        foreach (var job in jobs.Where(j => j.Stage == Stage.Ready).ToList())
        {
            if (why != null) { (job.Waiting, job.Skippable) = (why, false); continue; }
            if (env.Now() < job.NextTry) continue;
            string folder = job.Mod.Folder;
            if (!job.Asked && WaitsForOthers(folder)) { (job.Waiting, job.Blocked, job.Skippable) = ("another plugin is using temporary settings", true, true); job.NextTry = env.Now() + TimeSpan.FromSeconds(10); continue; }
            (job.Waiting, job.Skippable) = (null, false);
            job.Stage = Stage.Swapping;
            switch (swap.Start(ws, folder, job.Pack!, job.Offer, job.Mod.Heliosphere is { } copy ? new Move(copy, job.Groups, job.Agreed) : null))
            {
                case SwapStart.Started: viewsWanted = true; return;
                case SwapStart.NotOurs: Remove(job); (scanWanted, notBefore[folder]) = (true, checks.NextOf(job.Offer.Source)); break;   // the scan may see nothing new
                case SwapStart.LosesChoice: Hold(job, swap.Missing); break;
                case SwapStart.NotQuiet: (job.Stage, job.Blocked, job.Waiting, job.NextTry) = (Stage.Ready, true, "the mod's folder was just changed", swap.QuietAt); break;
                case SwapStart.Wait: (job.Stage, job.NextTry) = (Stage.Ready, env.Now() + TimeSpan.FromSeconds(5)); break;
                case var held:
                    (job.Stage, job.Blocked, job.NextTry) = (Stage.Ready, true, env.Now() + Minute);
                    if (++job.Refusals >= 5 && job.HeldUp == null)
                    {
                        job.HeldUp = held == SwapStart.NoJournal ? CantWrite : "Hebe can't replace this mod's folder. Close any window or program that has it open.";
                        notices.Problem(held == SwapStart.NoJournal ? CantWrite : $"Hebe can't replace {ModViews.Shown(job.Offer, job.Mod)}. Close any window or program that has its folder open.", folder);
                    }
                    break;
            }
            viewsWanted = true;
            if (swap.Busy) return;
        }
    }

    private bool WaitsForOthers(string folder)
    {
        bool held;
        try { held = penumbra.HasTemporarySettings(folder); }
        catch (Exception e) when (e is not OutOfMemoryException) { env.Log($"Penumbra: {e.Message}"); return true; }
        var waiting = store.Mod(folder)?.WaitingSince;
        if (!held)
        {
            if (waiting != null) store.Edit(folder).WaitingSince = null;
            return false;
        }
        if (waiting is not { } since || since > env.Now()) { store.Edit(folder).WaitingSince = env.Now(); return true; }
        return env.Now() - since < Day;
    }

    private void OnInstalled(SwapRecord done)
    {
        var (folder, sha) = (done.Folder, done.FeedSha);
        var job = jobs.Find(j => j.Mod.Folder == folder);
        string site = done.Source ?? Configuration.FirstSource;
        bool other = store.Mod(folder)?.IsAbout(site) == false;
        var r = store.Edit(folder, site);
        if (other) r.BaselineKey = done.Key;
        (r.BaselineSha, r.InstalledSha, r.TriedSha, r.TriedAt, r.WaitingSince) = (sha, sha, null, null, null);
        if (done.HeliosphereId is { } id)
        {
            r.Choice = UpdateRules.ChoiceOf(r, config.Heliosphere.GetValueOrDefault(id));
            r.BaselineKey = done.Key ?? job?.Offer.Key;   // not of whatever was in this folder before
            var copy = store.EditCopy(id);
            copy.Moved = true;
            copy.Held.Remove(done.MarkerSha ?? "");
        }
        store.SaveNow();
        problems.Remove(folder);
        // after a restart neither the job nor the mods are known yet; a moved mod isn't shown by its "[HS] …" name
        string name = done.HeliosphereId != null && job != null ? ModViews.Shown(job.Offer, job.Mod)
            : done.HeliosphereId == null && mods.ContainsKey(folder) ? ModViews.NameOf(mods, folder)
            : ModViews.Short(PackMeta.OfFolder(new Workspace(done.ModRoot).Mod(folder))?.Name ?? done.OldName);
        if (done.HeliosphereId == null) updated.Add((folder, name)); else moved.Add((site, folder, name));
        if (job != null) Remove(job);
        scanWanted = viewsWanted = true;
    }

    private void OnUndone(string folder, UpdateProblem why)
    {
        scanWanted = viewsWanted = true;   // the folder may have been away at the last scan
        if (jobs.Find(j => j.Mod.Folder == folder && j.Stage == Stage.Swapping) is { } job) Fail(job, why);
    }

    /// <summary>One notification of each kind for a whole batch, when nothing more is coming.</summary>
    private void Announce()
    {
        if (updated.Count + moved.Count == 0 || jobs.Any(j => !j.Blocked)) return;
        if (updated.Count > 0) notices.Updated(updated.ToList());
        foreach (var from in moved.GroupBy(m => m.Site)) notices.Moved(NameOf(from.Key), from.Select(m => (m.Folder, m.Name)).ToList());
        updated.Clear();
        moved.Clear();
    }

    // ---- small things

    private string NameOf(string site) => sources.Of(site)?.DisplayName ?? site;

    private void Changed(string folder)
    {
        store.Changed();
        viewsWanted = true;
        if (mods.TryGetValue(folder, out var mod)) Decide([mod]);
    }

    private void Drop(string folder) { if (jobs.Find(j => j.Mod.Folder == folder && j.Stage != Stage.Swapping) is { } job) Remove(job); }
    private void DropUnasked(Func<Job, bool> which) { foreach (var j in jobs.Where(j => !j.Asked && j.Stage != Stage.Swapping && which(j)).ToList()) Remove(j); }

    private void Remove(Job job)
    {
        job.Stop.Cancel();
        if (jobs.Remove(job) && job.Stage != Stage.Queued) cleanWanted = true;
        viewsWanted = true;
    }

    private void Clean(Workspace ws)
    {
        (cleanWanted, cleaning) = (false, true);
        Run(() =>
        {
            ws.Clean(true);
            ws.RemoveIfEmpty();
            Post(() => cleaning = false);
            return Task.CompletedTask;
        }, () => cleaning = false);
    }

    /// <summary>The old versions of a long batch go one by one, not all at the end.</summary>
    private void EmptyTrash(Workspace ws)
    {
        (trashWanted, emptying) = (false, true);
        Run(() =>
        {
            ws.Clean(false);
            Post(() => emptying = false);
            return Task.CompletedTask;
        }, () => emptying = false);
    }

    private void Post(Action action) => inbox.Enqueue(action);

    /// <summary>Anything unexpected is logged and the step forgotten, so one failure never stops Hebe for good.</summary>
    private void Run(Func<Task> work, Action failed) => env.Background(async () =>
    {
        try { await work().ConfigureAwait(false); }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        catch (Exception e)
        {
            env.Log($"Unexpected: {e}");
            Post(failed);
        }
    });

    // ---- views

    private void MakeViews()
    {
        (viewsWanted, nextViews) = (false, env.Now() + TimeSpan.FromMilliseconds(250));
        var next = new Dictionary<string, ModView>(StringComparer.OrdinalIgnoreCase);
        var shown = new Dictionary<string, Picture>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods.Values)
        {
            var d = Of(mod);
            UpdateProblem? problem = problems.TryGetValue(mod.Folder, out var p) ? p : null;
            if (ModViews.Of(mod, d, problem, Progress(mod.Folder), NameOf) is { } v) next[mod.Folder] = v;
            if (!config.HidePictures && d.Picture is { } picture) shown[mod.Folder] = picture;
        }
        (views, pictures) = (next, shown);
        settings = new SettingsView(sources.All.Select(s => new SiteView(s.Id, s.DisplayName, ModeOf(s))).ToList(),
                                    sources.All is [var only] ? checks.StatusOf(only.Id) : string.Join("\n", sources.All.Select(s => $"{s.DisplayName}: {checks.StatusOf(s.Id)}")),
                                    sources.All.Any(s => checks.CanAsk(s.Id)),
                                    next.Values.Where(v => v.NeedsAnswer).Select(v => (v.Folder, v.Name)).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList()) { ShowPictures = !config.HidePictures };
    }

    private JobProgress? Progress(string folder) => jobs.Find(j => j.Mod.Folder == folder) is not { } job ? null
        : job is { Stage: Stage.Ready, HeldUp: { } held } ? new JobProgress(held, false, true)
        : new JobProgress(job.Stage switch
        {
            Stage.Queued => "waiting for its turn",
            Stage.Downloading => $"downloading {(int)(job.Progress * 100)}%",
            Stage.Ready when job.Waiting != null => "waiting: " + job.Waiting,
            _ => "updating",
        }, job.Stage == Stage.Ready && job.Skippable && !job.Asked, false);

    /// <summary>A swap under way is finished at the next start: the journal has it.</summary>
    public void Dispose()
    {
        closing.Cancel();
        swap.Close();
        foreach (var j in jobs) j.Stop.Cancel();
        store.Close();
    }
}

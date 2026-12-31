using System.Collections.Concurrent;
using Hebe.Core;
using Hebe.Penumbra;
using Hebe.Settings;

namespace Hebe.Updates;

/// <summary>Where the updater works. Tests replace the clock, the background and the game.</summary>
public sealed record UpdaterEnvironment(Func<DateTime> Now, Func<Func<Task>, Task> Background, Func<bool> LoggedIn, Func<string?> WhyNotNow,
                                        Func<string, long> FreeSpace, Action<string> Log);

/// <summary>
/// Reads the mods and the sites' lists, decides, downloads one at a time and hands each pack to <see cref="ModSwap"/> at a safe moment.
/// <see cref="Tick"/> runs on the game thread; background work and clicks come back through a queue, so nothing needs a lock.
/// </summary>
public sealed partial class Updater : IDisposable
{
    private static readonly TimeSpan Day = TimeSpan.FromHours(24), Minute = TimeSpan.FromMinutes(1);

    private const string CantRead = "Hebe can't read its own settings, so updates wait. Close any program that has them open. Hebe keeps trying.";
    private const string CantWrite = "Hebe can't write to its own settings folder, so updates wait. Close any program that has it open. Hebe keeps trying.";

    private readonly IPenumbra penumbra;
    private readonly UpdateSources sources;
    private readonly SettingsStore store;
    private readonly ModSwap swap;
    private readonly INotices notices;
    private readonly UpdaterEnvironment env;
    private readonly InstalledMods reader;
    private readonly SourceChecks checks;
    private readonly PackPreparer preparer;
    private readonly ViewBuilder builder;
    private readonly OneAtATime scan = new(), clean = new(), trash = new();
    private readonly CancellationTokenSource closing = new();
    private readonly ConcurrentQueue<Action> inbox = new();
    private readonly List<UpdateJob> jobs = [];
    private readonly Dictionary<string, UpdateProblem> problems = new(StringComparer.Ordinal);
    /// <summary>When a pack that failed is tried again by itself. Another pack for the same mod doesn't wait.</summary>
    private readonly Dictionary<string, (string Sha, DateTime Until)> notBefore = new(StringComparer.Ordinal);
    /// <summary>Folder and hash of packs that were downloaded, at least in part, for nothing.</summary>
    private readonly HashSet<(string, string)> wasted = [];
    private readonly HashSet<(string, string, string)> announced = [];
    private readonly List<(string, string)> updated = [];
    private readonly List<(string Site, string Folder, string Name)> moved = [];
    private readonly DateTime started;
    private Configuration config => store.Current;

    private Workspace? space;
    private Dictionary<string, InstalledMod> mods = new(StringComparer.Ordinal);
    private bool recovered, viewsWanted = true, saidNoPenumbra, saidCantRead;
    private DateTime nextViews, nextRecover;
    private volatile Shown shown = Shown.Nothing;

    public Updater(IPenumbra penumbra, UpdateSources sources, SettingsStore store, ModSwap swap, INotices notices, UpdaterEnvironment env)
    {
        (this.penumbra, this.sources, this.store, this.swap, this.notices, this.env) = (penumbra, sources, store, swap, notices, env = env with { Log = new QuietLog(env.Log, env.Now).Log });
        reader = new InstalledMods(sources);
        checks = new SourceChecks(sources, env.Now);
        preparer = new PackPreparer(sources, penumbra, env.FreeSpace, env.Log);
        builder = new ViewBuilder(sources, checks);
        started = env.Now();
        swap.Installed += OnInstalled;
        swap.Undone += OnUndone;
        swap.Discarded += trash.Ask;
        swap.Stuck += (f, why) => notices.Problem(why == UpdateProblem.FolderInUse
            ? $"{ModViews.NameOf(mods, f)}: its folder is in use, so the update can't finish yet. Close any window or program that has it open. Hebe keeps trying."
            : CantWrite, f.Length > 0 ? f : null);
        swap.Abandoned += r =>
        {
            // Heliosphere put its copy back, during the move or after it: doing it again would only go round in circles
            if (r.HeliosphereId is { } id) store.EditCopy(id).Moved = true;
            if (jobs.Find(j => j.Folder == r.Folder) is { } job) Remove(job);
            scan.Ask();
        };
    }

    // ---- read by the drawing code, any time

    public ModView? ViewOf(string folder) => shown.Mods.TryGetValue(folder, out var v) ? v : null;
    /// <summary>Null while pictures are turned off, too.</summary>
    public Picture? PictureOf(string folder) => shown.Pictures.TryGetValue(folder, out var p) ? p : null;
    public SettingsView Settings => shown.Settings;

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
                DropUnasked(j => j.Folder == m.Folder);
            }
            Decide(same);
            return;
        }
        store.Edit(folder).Choice = mode;
        if (mode == UpdateMode.Never) Drop(folder);
        DropUnasked(j => j.Folder == folder);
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
            scan.Ask();
        });
    }

    public void ModAdded(string folder)
    {
        if (swap.Touching != folder) Post(scan.Ask);
    }

    public void ModMoved(string from, string to) => Post(() =>
    {
        Drop(from);
        if (config.Mods.Remove(from, out var r)) { config.Mods[to] = r; store.Changed(); }
        scan.Ask();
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
        if (busy && !swap.Busy) clean.Ask();
        if (penumbra.Usable && recovered) Work();
        else if (!penumbra.Usable && !saidNoPenumbra && env.Now() - started > Minute)
        {
            saidNoPenumbra = true;
            notices.Problem("Hebe needs Penumbra, up to date and turned on, to update your mods.", null);
        }
        Announce();
        store.Tick();
        if (viewsWanted || ((jobs.Count > 0 || !shown.Settings.CanCheck) && env.Now() >= nextViews)) MakeViews();
    }

    /// <summary>Until the settings are loaded nothing happens; clicks stay queued and count afterwards.</summary>
    private bool Load()
    {
        store.Tick();
        if (store.Loaded) return true;
        if (shown == Shown.Nothing) shown = Shown.Nothing with { Settings = SettingsView.Empty with { Status = "Hebe can't read its settings right now. It keeps trying." } };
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
            scan.Ask();
            clean.Ask();
        }
        Scan(space);
        if (!clean.Running && trash.TryStart()) Clean(space, trash, false);
        if (!trash.Running && !swap.Busy && jobs.All(j => j.Stage == JobStage.Queued) && clean.TryStart()) Clean(space, clean, true);
        if (env.LoggedIn()) foreach (var site in checks.Due) Check(site);
        StartDownload(space);
        StartSwap(space);
    }

    private void Scan(Workspace ws)
    {
        if (!scan.Wanted || scan.Running) return;
        List<string> folders;
        try { folders = penumbra.Mods().Keys.ToList(); }
        catch (Exception e) when (e is not OutOfMemoryException) { env.Log($"Penumbra: {e.Message}"); return; }
        scan.TryStart();
        Run(() =>
        {
            var found = reader.Read(ws.ModRoot, folders);
            Post(() =>
            {
                scan.Ended();
                if (space != ws) return;
                // a mod that is no longer what it was gets another try now
                foreach (var f in notBefore.Keys.Where(f => mods.TryGetValue(f, out var was) && (!found.TryGetValue(f, out var now) || now != was)).ToList()) notBefore.Remove(f);
                mods = found;
                foreach (var j in jobs.Where(j => j.Stage != JobStage.Swapping && (!mods.TryGetValue(j.Mod.Folder, out var now) || now.Heliosphere != j.Mod.Heliosphere)).ToList()) Remove(j);
                Decide(mods.Values);
            });
            return Task.CompletedTask;
        }, scan.Ended);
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
        mod, sources.Match(mod, store.Mod(mod.Folder)), store.Mod(mod.Folder), CopyRecord(mod), Modes, jobs.Exists(j => j.Folder == mod.Folder), env.Now()));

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
            bool about = only == null || (d.Source ?? mod.Heliosphere?.Source) == only;
            // the site may no longer offer what waits, and another may now suggest the mod
            if (about || jobs.Find(j => j.Folder == mod.Folder)?.Offer.Source == only)
            {
                if (d.Drop == JobDrop.All) Drop(mod.Folder);
                else if (d.Drop == JobDrop.Unasked) DropUnasked(j => j.Folder == mod.Folder);
            }
            if (!about) continue;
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

    private void Hold(UpdateJob job, IReadOnlyList<LostChoice> missing)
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
        if (jobs.Find(j => j.Folder == folder) is { } job)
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
        if (!asked && OnHold(mod.Folder, offer)) return;
        if (jobs.Find(j => j.Folder == mod.Folder) is { } job)
        {
            if ((job.Offer.Sha256 == offer.Sha256 && job.Offer.Source == offer.Source) || job.Stage == JobStage.Swapping) return;
            asked |= job.Asked;
            agreed ??= job.Agreed;
            Remove(job);   // a newer pack came out meanwhile
        }
        problems.Remove(mod.Folder);
        jobs.Add(new UpdateJob(mod, offer, asked) { Agreed = agreed ?? [] });
        viewsWanted = true;
    }

    private bool OnHold(string folder, Offer offer) => notBefore.TryGetValue(folder, out var hold) && hold.Sha == offer.Sha256 && env.Now() < hold.Until;

    // ---- downloading

    /// <summary>One at a time, and none while a finished pack waits its turn, unless that one is held up by something else.</summary>
    private void StartDownload(Workspace ws)
    {
        if (clean.Running || jobs.Any(j => j.Stage is JobStage.Downloading or JobStage.Swapping || (j.Stage == JobStage.Ready && !j.Blocked))) return;
        if (jobs.Find(j => j.Stage == JobStage.Queued) is not { } job) return;
        job.Stage = JobStage.Downloading;
        viewsWanted = true;
        Run(async () =>
        {
            var (pack, problem) = await preparer.Prepare(ws, job.Mod, job.Offer, new Reporter(p => job.Progress = p), job.Stop.Token).ConfigureAwait(false);
            Post(() =>
            {
                if (!jobs.Contains(job)) { clean.Ask(); return; }
                if (problem is { } p) Fail(job, p);
                else if (pack == null) Remove(job);
                else (job.Pack, job.Stage) = (pack, JobStage.Ready);
                viewsWanted = true;
            });
        }, () => Remove(job));
    }

    private sealed class Reporter(Action<double> report) : IProgress<double> { public void Report(double value) => report(value); }

    private void Fail(UpdateJob job, UpdateProblem problem)
    {
        string folder = job.Mod.Folder;
        if (job.Mod.Heliosphere != null && problem is UpdateProblem.BadPack or UpdateProblem.UnsafePack or UpdateProblem.PenumbraRefused) { Hold(job, []); return; }
        problems[folder] = problem;
        if (UpdateProblems.IsAboutTheFile(problem))
        {
            var r = store.Edit(folder, job.Offer.Source);
            (r.TriedSha, r.TriedAt) = (job.Offer.Sha256, env.Now());
        }
        else
        {
            // the second time, it isn't downloaded at every check any more
            bool again = job.Progress > 0 && !wasted.Add((folder, job.Offer.Sha256));
            notBefore[folder] = (job.Offer.Sha256, again ? env.Now() + Day : checks.NextOf(job.Offer.Source));
        }
        Remove(job);
    }

    // ---- swapping

    private void StartSwap(Workspace ws)
    {
        if (swap.Busy) return;
        var why = env.WhyNotNow();
        foreach (var job in jobs.Where(j => j.Stage == JobStage.Ready).ToList())
        {
            if (why != null) { (job.Waiting, job.Skippable) = (why, false); continue; }
            if (job.Scanning || env.Now() < job.NextTry) continue;
            string folder = job.Mod.Folder;
            if (!job.Asked && WaitsForOthers(folder)) { (job.Waiting, job.Blocked, job.Skippable) = ("another plugin is using temporary settings", true, true); job.NextTry = env.Now() + TimeSpan.FromSeconds(10); continue; }
            (job.Waiting, job.Skippable) = (null, false);
            job.Stage = JobStage.Swapping;
            var looked = job.Scan;
            job.Scan = null;
            switch (swap.Start(ws, folder, job.Pack!.Meta, job.Offer, job.Mod.Heliosphere is { } copy ? new Move(copy, job.Pack.Groups, job.Agreed) : null, looked))
            {
                case SwapStart.Started: viewsWanted = true; return;
                case SwapStart.NotOurs: Remove(job); scan.Ask(); notBefore[folder] = (job.Offer.Sha256, checks.NextOf(job.Offer.Source)); break;   // the scan may see nothing new
                case SwapStart.ScanFirst: job.Stage = JobStage.Ready; LookAt(ws, job); break;
                case SwapStart.LosesChoice(var missing): Hold(job, missing); break;
                case SwapStart.NotQuiet(var until): (job.Stage, job.Blocked, job.Waiting, job.NextTry) = (JobStage.Ready, true, "the mod's folder was just changed", until); break;
                case SwapStart.Wait: (job.Stage, job.NextTry) = (JobStage.Ready, env.Now() + TimeSpan.FromSeconds(5)); break;
                case var held:
                    (job.Stage, job.Blocked, job.NextTry) = (JobStage.Ready, true, env.Now() + Minute);
                    if (++job.Refusals >= 5 && job.HeldUp == null)
                    {
                        job.HeldUp = held is SwapStart.NoJournal ? CantWrite : "Hebe can't replace this mod's folder. Close any window or program that has it open.";
                        notices.Problem(held is SwapStart.NoJournal ? CantWrite : $"Hebe can't replace {ModViews.Shown(job.Offer, job.Mod)}. Close any window or program that has its folder open.", folder);
                    }
                    break;
            }
            viewsWanted = true;
            if (swap.Busy) return;
        }
    }

    /// <summary>The swap is tried again in the frame that gets the answer.</summary>
    private void LookAt(Workspace ws, UpdateJob job)
    {
        job.Scanning = true;
        Run(() =>
        {
            var seen = FolderScan.Of(ws.Mod(job.Folder), env.Now);
            Post(() => (job.Scan, job.Scanning) = (seen, false));
            return Task.CompletedTask;
        }, () => (job.Scanning, job.Blocked, job.NextTry) = (false, true, env.Now() + Minute));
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
        var job = jobs.Find(j => j.Folder == folder);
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
        wasted.Remove((folder, sha));
        // after a restart neither the job nor the mods are known yet; a moved mod isn't shown by its "[HS] …" name
        string name = done.HeliosphereId != null && job != null ? ModViews.Shown(job.Offer, job.Mod)
            : done.HeliosphereId == null && mods.ContainsKey(folder) ? ModViews.NameOf(mods, folder)
            : ModViews.Short(PackMeta.OfFolder(new Workspace(done.ModRoot).Mod(folder))?.Name ?? done.OldName);
        if (done.HeliosphereId == null) updated.Add((folder, name)); else moved.Add((site, folder, name));
        if (job != null) Remove(job);
        viewsWanted = true;
        scan.Ask();
    }

    private void OnUndone(string folder, UpdateProblem why)
    {
        viewsWanted = true;
        scan.Ask();   // the folder may have been away at the last scan
        if (jobs.Find(j => j.Folder == folder && j.Stage == JobStage.Swapping) is { } job) Fail(job, why);
    }

    /// <summary>One notification of each kind for a whole batch, when nothing more is coming.</summary>
    private void Announce()
    {
        if (updated.Count + moved.Count == 0 || jobs.Any(j => !j.Blocked)) return;
        if (updated.Count > 0) notices.Updated(updated.ToList());
        foreach (var from in moved.GroupBy(m => m.Site)) notices.Moved(sources.NameOf(from.Key), from.Select(m => (m.Folder, m.Name)).ToList());
        updated.Clear();
        moved.Clear();
    }

    // ---- small things

    private void Changed(string folder)
    {
        store.Changed();
        viewsWanted = true;
        if (mods.TryGetValue(folder, out var mod)) Decide([mod]);
    }

    private void Drop(string folder) { if (jobs.Find(j => j.Folder == folder && j.Stage != JobStage.Swapping) is { } job) Remove(job); }
    private void DropUnasked(Func<UpdateJob, bool> which) { foreach (var j in jobs.Where(j => !j.Asked && j.Stage != JobStage.Swapping && which(j)).ToList()) Remove(j); }

    private void Remove(UpdateJob job)
    {
        job.Stop.Cancel();
        if (jobs.Remove(job) && job.Stage != JobStage.Queued) clean.Ask();
        viewsWanted = true;
    }

    /// <param name="staged">Also what a stopped download left.</param>
    private void Clean(Workspace ws, OneAtATime which, bool staged) => Run(() =>
    {
        ws.Clean(staged);
        if (staged) ws.RemoveIfEmpty();
        Post(which.Ended);
        return Task.CompletedTask;
    }, which.Ended);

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
        shown = builder.Make(mods.Values.Select(StateOf), Modes, !config.HidePictures);
    }

    private ModState StateOf(InstalledMod m) => new(m, Of(m), problems.TryGetValue(m.Folder, out var p) ? p : null, jobs.Find(j => j.Folder == m.Folder)?.Shown);

    /// <summary>A swap under way is finished at the next start: the journal has it.</summary>
    public void Dispose()
    {
        closing.Cancel();
        swap.Close();
        foreach (var j in jobs) j.Stop.Cancel();
        store.Close();
    }
}

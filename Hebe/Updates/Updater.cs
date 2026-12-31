using System.Collections.Concurrent;
using Hebe.Core;
using Hebe.Penumbra;
using Hebe.Settings;

namespace Hebe.Updates;

/// <summary>Where the updater works. Tests replace the clock, the background and the game.</summary>
public sealed record UpdaterEnvironment(Func<DateTime> Now, Func<Func<Task>, Task> Background, Func<bool> LoggedIn, Func<string?> WhyNotNow,
                                        Func<string, long> FreeSpace, Action<string> Log);

/// <summary>
/// Runs the steps in order: read the mods, read the feed, decide, download one at a time, and hand each finished pack to
/// <see cref="ModSwap"/> at a safe moment. <see cref="Tick"/> runs on the game thread every frame; background work and
/// clicks come back through a queue, so nothing here needs a lock.
/// </summary>
public sealed class Updater : IDisposable
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(4);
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
    private readonly IUpdateSource source;
    private readonly SettingsStore store;
    private readonly ModSwap swap;
    private readonly INotices notices;
    private readonly UpdaterEnvironment env;
    private readonly InstalledMods reader = new();
    private readonly CancellationTokenSource closing = new();
    private readonly ConcurrentQueue<Action> inbox = new();
    private readonly List<Job> jobs = [];
    private readonly Dictionary<string, UpdateProblem> problems = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> notBefore = new(StringComparer.Ordinal);
    private readonly HashSet<(string, string)> announced = [];
    private readonly List<(string, string)> updated = [], moved = [];
    private readonly DateTime started;
    private Configuration config => store.Current;

    private Workspace? space;
    private Dictionary<string, InstalledMod> mods = new(StringComparer.Ordinal);
    private bool recovered, scanWanted, scanning, checking, cleaning, cleanWanted, trashWanted, emptying, viewsWanted = true, saidNoPenumbra, saidCantRead;
    private DateTime nextCheck, nextViews, nextRecover;
    private DateTime? lastAttempt;
    private string status = "Not checked yet.";
    private volatile IReadOnlyDictionary<string, ModView> views = new Dictionary<string, ModView>();
    private volatile IReadOnlyDictionary<string, Picture> pictures = new Dictionary<string, Picture>();
    private volatile SettingsView settings = SettingsView.Empty;

    public Updater(IPenumbra penumbra, IUpdateSource source, SettingsStore store, ModSwap swap, INotices notices, UpdaterEnvironment env)
    {
        (this.penumbra, this.source, this.store, this.swap, this.notices, this.env) = (penumbra, source, store, swap, notices, env);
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
    public void AcceptAuthor(string folder) => Post(() => { store.Edit(folder, source.Id).AuthorAccepted = true; Changed(folder); });
    public void Confirm(string folder, string key) => Post(() => { store.Edit(folder, source.Id).ConfirmedKey = key; Changed(folder); });
    public void Refuse(string folder) => Post(() => { store.Edit(folder, source.Id).Refused = true; Drop(folder); Changed(folder); });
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
    public void ChooseForSource(UpdateMode mode) => Post(() =>
    {
        config.SourceModes[source.Id] = mode;
        DropUnasked(_ => true);
        store.Changed();
        Decide(mods.Values);
    });
    public void ShowPictures(bool show) => Post(() => { config.HidePictures = !show; store.Changed(); viewsWanted = true; });
    public void CheckNow() => Post(() => { if (!checking && (lastAttempt is not { } l || env.Now() - l >= Minute)) nextCheck = env.Now(); });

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
        if (!checking && env.LoggedIn() && env.Now() >= nextCheck) Check();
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

    private void Check()
    {
        (checking, lastAttempt, nextCheck) = (true, env.Now(), env.Now() + CheckEvery);
        viewsWanted = true;
        Run(async () =>
        {
            string result = "Last checked {0}.";
            try { await source.Refresh(closing.Token).ConfigureAwait(false); }
            catch (NewerSchemaException) { result = $"Hebe needs an update to read {source.DisplayName}'s list."; }
            catch (Exception e) when (e is UpdateException or InvalidDataException or IOException)
            {
                env.Log($"{source.DisplayName}: {e.Message}");
                result = $"{source.DisplayName}'s list couldn't be read {{0}}. Hebe tries again later.";
            }
            Post(() =>
            {
                checking = false;
                status = string.Format(result, "at " + env.Now().ToLocalTime().ToString("HH:mm"));
                Decide(mods.Values);
            });
        }, () => checking = false);
    }

    // ---- deciding

    private void Decide(IEnumerable<InstalledMod> which)
    {
        var news = new List<(string, string)>();
        foreach (var mod in which.ToList())
        {
            config.Mods.TryGetValue(mod.Folder, out var known);
            if (known?.Refused == true) continue;
            if (mod.Heliosphere is { } copy) { DecideMove(mod, copy); continue; }
            var match = source.Match(mod, known?.ConfirmedKey);
            // a copy still to be asked about is remembered too, so a new pack with the same version is noticed there as well
            var offer = match switch { MatchResult.Found f => f.Offer, MatchResult.Suggest { Offers: [var only] } => only, _ => null };
            if (offer is not { Auto: true }) continue;
            bool newer = IsNewer(mod, offer);
            if (Baseline(known, offer) == null) { known = store.Edit(mod.Folder, offer.Source); (known.BaselineSha, known.BaselineKey) = (offer.Sha256, offer.Key); }
            if (!newer || match is not MatchResult.Found || (UpdateRules.AsksAuthor(mod.Author, offer) && known?.AuthorAccepted != true)) continue;
            var mode = ModeOf(mod);
            if (mode == UpdateMode.Automatic) Enqueue(mod, offer, false);
            else if (mode == UpdateMode.NotifyOnly && announced.Add((mod.Folder, offer.Sha256))) news.Add((mod.Folder, ModViews.Shown(offer, mod)));
        }
        if (news.Count > 0) notices.Available(news);
        viewsWanted = true;
    }

    /// <summary>
    /// A copy from Heliosphere moves by itself only while everything speaks for it. Nothing is said under "Notify only":
    /// Heliosphere keeps the copy up to date, so its page is enough.
    /// </summary>
    private void DecideMove(InstalledMod mod, HeliosphereCopy copy)
    {
        var offer = MoveOffer(mod);
        if (offer == null) { Drop(mod.Folder); return; }
        if (offer.AskBeforeMove || ModeOf(mod) != UpdateMode.Automatic) { DropUnasked(j => j.Mod.Folder == mod.Folder); return; }
        // a second folder of a mod that has just moved keeps its place in the batch
        if ((config.Heliosphere.TryGetValue(copy.Id, out var r) && r.Moved && !jobs.Any(j => j.Mod.Folder == mod.Folder)) || Held(copy, offer) != null) return;
        Enqueue(mod, offer, false);
    }

    /// <summary>The site's pack for a copy, unless it is older or Hebe can't install it.</summary>
    private Offer? MoveOffer(InstalledMod mod) => source.Match(mod, null) is MatchResult.Found { Offer: { Auto: true } offer } && UpdateRules.CanMove(mod, offer) ? offer : null;

    private HeldMove? Held(HeliosphereCopy copy, Offer offer) =>
        config.Heliosphere.TryGetValue(copy.Id, out var r) && r.Held.TryGetValue(copy.MarkerSha, out var h) && h.Pack == offer.Sha256 ? h : null;

    private void Hold(Job job, IReadOnlyList<LostChoice> missing)
    {
        var copy = job.Mod.Heliosphere!;
        var held = store.EditCopy(copy.Id).Held;
        foreach (var old in held.Where(h => h.Value.Pack != job.Offer.Sha256).Select(h => h.Key).ToList()) held.Remove(old);
        held[copy.MarkerSha] = new HeldMove { Pack = job.Offer.Sha256, Missing = missing.ToList() };
        problems.Remove(job.Mod.Folder);
        Remove(job);
    }

    private bool IsNewer(InstalledMod mod, Offer offer)
    {
        if (mod.Heliosphere != null) return UpdateRules.CanMove(mod, offer);
        config.Mods.TryGetValue(mod.Folder, out var r);
        return UpdateRules.IsNewer(mod.Version, offer, Baseline(r, offer), r?.InstalledSha);
    }

    /// <summary>A hash remembered for another of the source's mods says nothing about this one.</summary>
    private static string? Baseline(ModRecord? r, Offer offer) => r?.BaselineKey == null || r.BaselineKey == offer.Key ? r?.BaselineSha : null;

    private UpdateMode ModeOf(InstalledMod mod) => UpdateRules.Effective(ChoiceOf(mod.Folder, mod.Heliosphere?.Id), SourceMode, source.DefaultMode);
    /// <summary>A copy's choice is kept by its ID; one made before Heliosphere took the folder over still counts until then.</summary>
    private UpdateMode? ChoiceOf(string folder, string? id) =>
        (id != null && config.Heliosphere.TryGetValue(id, out var c) ? c.Choice : null) ?? (config.Mods.TryGetValue(folder, out var r) ? r.Choice : null);
    private UpdateMode? SourceMode => config.SourceModes.TryGetValue(source.Id, out var m) && m != UpdateMode.Never ? m : null;

    private bool TriedToday(string folder, Offer offer) =>
        config.Mods.TryGetValue(folder, out var r) && r.TriedSha == offer.Sha256 && r.TriedAt is { } at && env.Now() - at < Day && env.Now() >= at;

    private void Ask(string folder, IReadOnlyList<LostChoice>? agreed = null)
    {
        if (jobs.Find(j => j.Mod.Folder == folder) is { } job)
        {
            job.Asked = true;
            job.Agreed = agreed ?? job.Agreed;
            if (job.Skippable) job.NextTry = default;
            return;
        }
        if (!mods.TryGetValue(folder, out var mod)) return;
        config.Mods.TryGetValue(folder, out var r);
        if (mod.Heliosphere != null)
        {
            if (r?.Refused != true && ModeOf(mod) != UpdateMode.Never && MoveOffer(mod) is { } own) Enqueue(mod, own, true, agreed);
            return;
        }
        if (r?.Refused == true || source.Match(mod, r?.ConfirmedKey) is not MatchResult.Found { Offer: { Auto: true } offer }) return;
        if (UpdateRules.AsksAuthor(mod.Author, offer) && r?.AuthorAccepted != true) return;
        Enqueue(mod, offer, true);
    }

    private void Enqueue(InstalledMod mod, Offer offer, bool asked, IReadOnlyList<LostChoice>? agreed = null)
    {
        if (TriedToday(mod.Folder, offer) || (!asked && notBefore.TryGetValue(mod.Folder, out var t) && env.Now() < t)) return;
        if (jobs.Find(j => j.Mod.Folder == mod.Folder) is { } job)
        {
            if (job.Offer.Sha256 == offer.Sha256 || job.Stage == Stage.Swapping) return;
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
                await source.Download(job.Offer, file, new Reporter(p => job.Progress = p), stop).ConfigureAwait(false);
                pack = unpacker.Unpack(file, ws.Tmp(folder), stop);
                File.Delete(file);
                if (job.Mod.Heliosphere != null)
                {
                    // matched by name alone, so the pack itself must lead back to the same mod; and the player must be told of every loss
                    if (source.Match(new InstalledMod(folder, pack.Name, pack.Author, pack.Version, pack.Website), null) is not MatchResult.Found same || same.Offer.Key != job.Offer.Key)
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
        else notBefore[folder] = nextCheck;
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
                case SwapStart.NotOurs: Remove(job); (scanWanted, notBefore[folder]) = (true, nextCheck); break;   // the scan may see nothing new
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
            r.Choice = ChoiceOf(folder, id);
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
        (done.HeliosphereId == null ? updated : moved).Add((folder, name));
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
        if (moved.Count > 0) notices.Moved(moved.ToList());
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
            config.Mods.TryGetValue(mod.Folder, out var r);
            var match = source.Match(mod, r?.ConfirmedKey);
            var offer = (match as MatchResult.Found)?.Offer;
            bool newer = match switch { MatchResult.Found f => IsNewer(mod, f.Offer), MatchResult.Suggest s => s.Offers.Any(o => IsNewer(mod, o)), _ => false };
            var facts = new ModFacts(mod, match, r, newer, offer != null && TriedToday(mod.Folder, offer), problems.TryGetValue(mod.Folder, out var p) ? p : null, Progress(mod.Folder));
            if (mod.Heliosphere is { } copy)
                facts = facts with
                {
                    Copy = config.Heliosphere.GetValueOrDefault(copy.Id), Choice = ChoiceOf(mod.Folder, copy.Id), Mode = ModeOf(mod), Held = offer == null ? null : Held(copy, offer),
                };
            if (ModViews.Of(facts, source.DisplayName) is { } v) next[mod.Folder] = v;
            if (!config.HidePictures && ModViews.PictureOf(mod, match, r) is { } picture) shown[mod.Folder] = picture;
        }
        (views, pictures) = (next, shown);
        settings = new SettingsView(source.DisplayName, SourceMode ?? source.DefaultMode, checking ? "Checking…" : status,
                                    !checking && (lastAttempt is not { } l || env.Now() - l >= Minute),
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

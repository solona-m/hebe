using System.Diagnostics;
using System.Text.Json;
using Hebe.Core;
using Hebe.Penumbra;

namespace Hebe.Updates;

/// <summary>How a swap began. Unless it is <see cref="Started"/>, nothing has changed.</summary>
public abstract record SwapStart
{
    public sealed record Started : SwapStart;
    /// <summary>Penumbra didn't answer everything, or an earlier swap isn't finished.</summary>
    public sealed record Wait : SwapStart;
    /// <summary>Something has the mod's folder open.</summary>
    public sealed record InUse : SwapStart;
    /// <summary>The mod is gone, isn't an ordinary folder, or Heliosphere keeps it now.</summary>
    public sealed record NotOurs : SwapStart;
    public sealed record NoJournal : SwapStart;
    /// <summary>All is well, but a fresh <see cref="FolderScan"/> is needed first.</summary>
    public sealed record ScanFirst : SwapStart;
    /// <summary>Something wrote into the folder a moment ago, maybe Heliosphere.</summary>
    public sealed record NotQuiet(DateTime Until) : SwapStart;
    /// <summary>The pack lacks options the player uses and wasn't told of. <paramref name="Missing"/> has them all, by exact name.</summary>
    public sealed record LosesChoice(IReadOnlyList<LostChoice> Missing) : SwapStart;
}

/// <summary>When anything in a mod's folder was last written. Reading through a large mod takes long, so it is done before the swap, off the game thread.</summary>
/// <param name="At">When the scan ended.</param>
public readonly record struct FolderScan(DateTime LastWritten, DateTime At)
{
    public static FolderScan Of(string folder, Func<DateTime> now) => new(Workspace.LastWritten(folder, now()), now());
}

/// <summary>Taking a mod over from Heliosphere: the copy as it was scanned, the new pack's groups, and the losses the player agreed to.</summary>
public sealed record Move(HeliosphereCopy Copy, IReadOnlyList<ModGroup> Groups, IReadOnlyList<LostChoice> Agreed);

/// <summary>
/// Puts a new version in a mod's place: the whole folder is renamed away and the new one renamed in, and between the two
/// Penumbra drops the mod, then adds it. A plain reload isn't used because Penumbra throws when a pack has fewer groups
/// than before, which leaves the mod enabled but without effect (docs/adr/0002). Undoing a swap and recovering after a
/// crash go through the same routine. The journal, written before anything moves, has the last word on settings.
/// Game thread only; <see cref="Tick"/> every frame.
/// </summary>
/// <param name="step">For tests: called between steps, where a crash is imitated.</param>
public sealed class ModSwap(IPenumbra penumbra, OtherManagers managers, SwapJournal journal, Func<DateTime> now, Action<string> log, Action<TimeSpan>? sleep = null, Action<string>? step = null)
{
    private enum Phase { Starting, PuttingBack, WaitingForPenumbra, Restoring, Finishing, Closing }

    private enum Goal
    {
        NewStays,
        OldReturns,
        /// <summary>Nothing is put back or restored: only what is set aside goes.</summary>
        LeaveAlone,
    }

    /// <summary>One swap, from the journal's first write until the journal is gone.</summary>
    private sealed class Running(SwapRecord record, Workspace space, DateTime now)
    {
        public SwapRecord Record = record;
        public readonly Workspace Space = space;
        public Phase Phase;
        public Goal Goal;
        /// <summary>Why the old version returns, if it does.</summary>
        public UpdateProblem Cause = UpdateProblem.PenumbraSilent;
        public bool Reported;
        public DateTime NextTry = now, LastWrite = now;
        public int Refusals, Adds, Rounds, Closes;

        public IEnumerator<bool>? Restoring;
        public readonly HashSet<Guid> Restored = [];
        /// <summary>The place in the list is dealt with.</summary>
        public bool Placed;
        /// <summary>A write of this round didn't get through.</summary>
        public bool Unanswered;
    }

    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan KeepJournal = TimeSpan.FromSeconds(10);
    /// <summary>How long a folder of Heliosphere's making must have been left alone: it may be in the middle of an update.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan ScanLasts = TimeSpan.FromSeconds(5);

    private readonly Action<TimeSpan> sleep = sleep ?? Thread.Sleep;
    private readonly Queue<SwapRecord> leftovers = new();
    private Running? current;
    /// <summary>Penumbra failed to answer since this was last cleared.</summary>
    private bool silent;
    private int locked;

    /// <summary>Only while one is under way.</summary>
    private Running Swap => current ?? throw new InvalidOperationException("no swap");

    /// <summary>From the first rename until the journal is gone. No other swap starts meanwhile.</summary>
    public bool Busy => current != null || journal.Exists;

    /// <summary>The mod whose own ModDeleted and ModAdded are Hebe's doing right now.</summary>
    public string? Touching { get; private set; }

    /// <summary>The new version is in, and that is on disk.</summary>
    public event Action<SwapRecord>? Installed;
    /// <summary>The old version is back, and why.</summary>
    public event Action<string, UpdateProblem>? Undone;
    /// <summary>Heliosphere keeps the mod now, or it is gone: Hebe has nothing more to do with it.</summary>
    public event Action<SwapRecord>? Abandoned;
    /// <summary>Hebe can't go on yet and keeps trying: the folder is in use, or the journal can't be written.</summary>
    public event Action<string, UpdateProblem>? Stuck;
    /// <summary>There is something in the trash.</summary>
    public event Action? Discarded;

    public SwapStart Start(Workspace workspace, string folder, PackMeta pack, Offer offer, Move? move = null, FolderScan? scan = null)
    {
        if (Busy) return new SwapStart.Wait();
        string target = workspace.Mod(folder);
        SwapRecord r;
        bool mustBeQuiet = move != null || OtherManagers.HasPrefix(target);
        try
        {
            if (!penumbra.Mods().TryGetValue(folder, out _) || !Directory.Exists(target)) return new SwapStart.NotOurs();
            var installed = PackMeta.OfFolder(target);
            if (Workspace.IsLink(target) || (move == null ? managers.IsManaged(target, installed?.Website) : managers.OwnCopy(target) != move.Copy)) return new SwapStart.NotOurs();
            var place = penumbra.ListPlace(folder);
            var saved = penumbra.Collections().Select(c => new SavedCollection(c, penumbra.OwnSettings(c, folder))).ToList();
            if (move != null)
            {
                var missing = saved.Where(c => c.Settings != null).SelectMany(c => SettingsCarry.Lost(c.Settings!.Options, move.Groups)).Distinct().ToList();
                if (missing.Except(move.Agreed).Any()) return new SwapStart.LosesChoice(missing);
            }
            string name = installed?.Name ?? "";
            r = new SwapRecord(workspace.ModRoot, folder, SwapStage.Swapping, offer.Sha256, name, pack.Version, place, IsDefaultName(place, name), saved)
                { HeliosphereId = move?.Copy.Id, MarkerSha = move?.Copy.MarkerSha, Source = offer.Source, Key = offer.Key };
        }
        catch (Exception e) when (IsPenumbras(e))
        {
            log($"Penumbra didn't answer before the update of {folder}: {e.Message}");
            return new SwapStart.Wait();
        }
        if (mustBeQuiet)
        {
            if (scan is not { } s || now() - s.At > ScanLasts) return new SwapStart.ScanFirst();
            if (s.LastWritten + Quiet > now()) return new SwapStart.NotQuiet(s.LastWritten + Quiet);
        }
        if (!workspace.ToTrash(workspace.Old(folder))) return new SwapStart.InUse();
        if (!journal.Save(r)) return new SwapStart.NoJournal();
        Begin(r, workspace);
        step?.Invoke("journal written");
        if (!Workspace.Move(target, workspace.Old(folder)))
        {
            End();
            return new SwapStart.InUse();
        }
        step?.Invoke("old set aside");
        // Heliosphere took the mod over, or updated it, in the last moment. This scan can't wait for the background: until the new
        // folder is in, Penumbra reads files that aren't there
        bool taken = move == null ? OtherManagers.HasMarker(workspace.Old(folder)) : managers.OwnCopy(workspace.Old(folder)) != move.Copy;
        var quietAt = mustBeQuiet && !taken ? Workspace.LastWritten(workspace.Old(folder), now()) + Quiet : default;
        if (taken || quietAt > now())
        {
            if (Workspace.Move(workspace.Old(folder), target)) End(); else PutBackLater();
            return taken ? new SwapStart.NotOurs() : new SwapStart.NotQuiet(quietAt);
        }
        if (!Drop()) { PutBack(); return new SwapStart.Started(); }
        step?.Invoke("dropped");
        if (!MoveIn()) { Swap.Cause = UpdateProblem.FolderInUse; PutBack(); return new SwapStart.Started(); }
        step?.Invoke("new in place");
        // the folder was checked before it was moved, so a meta.json that can't be read this moment is no reason to go back
        silent = false;
        if (!Add() || (PackMeta.OfFolder(target) is { } loaded && loaded.Version != pack.Version))
        {
            // only when Penumbra answered and still doesn't list it is the pack to blame
            Swap.Cause = silent ? UpdateProblem.PenumbraSilent : UpdateProblem.PenumbraRefused;
            PutBack();
            return new SwapStart.Started();
        }
        step?.Invoke("added");
        MarkSwapped();
        step?.Invoke("swapped");
        StartRestoring();
        return new SwapStart.Started();
    }

    /// <summary>
    /// After a start: finishes or undoes what the journal and .hebe say was going on. The folders are put right even
    /// without Penumbra. False when it can't be told yet, because Penumbra, the drive or the journal isn't ready.
    /// </summary>
    public bool Recover()
    {
        var (state, r) = journal.Load();
        if (state == JournalState.InUse)
        {
            if (++locked == 30) Stuck?.Invoke("", UpdateProblem.Disk);
            return false;
        }
        string? penumbras = penumbra.Usable ? Ask(penumbra.ModRoot, null) : null;
        string? root = r?.ModRoot ?? penumbras;
        if (string.IsNullOrEmpty(root)) return false;
        if (!Directory.Exists(root))
        {
            // the drive may still come back, unless Penumbra has moved on to another folder
            if (r == null || penumbras == null || !Directory.Exists(penumbras) || SamePath(root, penumbras)) return false;
            return journal.Delete();
        }
        // from here on "old" alone says what to do, so a damaged journal has nothing left to give
        if (state == JournalState.Damaged && !journal.Delete()) return false;
        var ws = new Workspace(root);
        foreach (var name in ws.SetAside())
            if (name != r?.Folder && PackPaths.IsFolderIn(root, name)) leftovers.Enqueue(new SwapRecord(root, name, SwapStage.Swapping, "", "", "", "", true, []));
        if (r != null) Resume(r, ws, true); else NextLeftover();
        return true;
    }

    private void NextLeftover()
    {
        if (leftovers.TryDequeue(out var next)) Resume(next, new Workspace(next.ModRoot), false);
    }

    private void Resume(SwapRecord r, Workspace ws, bool journaled)
    {
        Begin(r, ws);
        bool here = Directory.Exists(ws.Mod(r.Folder)), old = Directory.Exists(ws.Old(r.Folder));
        // Heliosphere's now, removed after the update, or done but for the tidying; without a journal, a mod in its place stays
        if (Theirs(ws.Mod(r.Folder)) || (!here && (r.Stage == SwapStage.Swapped || !old)) || r.Restored || (!journaled && here)) { Abandon(); return; }
        if (r.Stage == SwapStage.Swapping && old) { PutBack(); return; }
        Swap.Goal = r.Stage == SwapStage.Swapping ? Goal.OldReturns : Goal.NewStays;
        Swap.Phase = Phase.WaitingForPenumbra;
    }

    public void Tick()
    {
        if (current == null || now() < current.NextTry) return;
        switch (current.Phase)
        {
            case Phase.PuttingBack:
                PutBack();
                break;
            case Phase.WaitingForPenumbra when penumbra.Usable:
                if (SameRoot() is not { } same) Swap.NextTry = now() + Second;
                else if (!same) Swap.Phase = Phase.Finishing;   // another mod folder now: nothing to restore there
                else if (IsListed() == true || Add()) { if (current.Goal == Goal.LeaveAlone) Abandon(); else StartRestoring(); }
                else if (++Swap.Adds >= 5) { log($"Penumbra won't list {Swap.Record.Folder}."); Swap.Phase = Phase.Finishing; }
                else Swap.NextTry = now() + Second;
                break;
            case Phase.Restoring:
                Restore();
                break;
            case Phase.Finishing:
                Finish();
                break;
            case Phase.Closing:
                End();
                break;
        }
    }

    private void Begin(SwapRecord r, Workspace ws) => current = new Running(r, ws, now());

    /// <summary>Over only when the journal is gone: one left behind would bring old settings back at the next start.</summary>
    private void End()
    {
        Touching = null;
        if (!journal.Delete())
        {
            (Swap.Phase, Swap.NextTry) = (Phase.Closing, now() + Second);
            if (++Swap.Closes == 30) Stuck?.Invoke(Swap.Record.Folder, UpdateProblem.Disk);
            return;
        }
        current = null;
        NextLeftover();
    }

    private void Abandon()
    {
        (Swap.Goal, Swap.Phase) = (Goal.LeaveAlone, Phase.Finishing);
        Finish();
    }

    /// <summary>For a mod that is in its place but may be missing from Penumbra's list.</summary>
    private void AbandonListed()
    {
        (Swap.Goal, Swap.Phase, Swap.NextTry) = (Goal.LeaveAlone, Phase.WaitingForPenumbra, now());
        if (penumbra.Usable) Tick();
    }

    /// <summary>
    /// Whether the folder in the mod's place is Heliosphere's. The marker itself, not "can't be read": this decides what
    /// is thrown away. A mod being moved has a marker of its own, which counts only while its folder can't be anything
    /// but the old one: not swapped, and nothing set aside. Otherwise even the same marker means Heliosphere put its copy back.
    /// </summary>
    private bool Theirs(string target) =>
        HasMarkerFile(target) && !(Swap.Record is { Stage: SwapStage.Swapping, MarkerSha: { } own } && !Directory.Exists(Swap.Space.Old(Swap.Record.Folder)) && OtherManagers.MarkerSha(target) == own);

    /// <summary>The same for the version set aside, where the mod's own marker is expected.</summary>
    private bool TheirsAside(string old) => HasMarkerFile(old) && (Swap.Record.MarkerSha is not { } own || OtherManagers.MarkerSha(old) != own);

    private static bool HasMarkerFile(string folder) => File.Exists(Path.Combine(folder, OtherManagers.HeliosphereFile));

    /// <summary>When Hebe is turned off: a swap whose settings are back needs no second round at the next start.</summary>
    public void Close()
    {
        if (current is { Phase: Phase.Closing } || (current is { Phase: Phase.Finishing, Reported: true } c && !Directory.Exists(c.Space.Old(c.Record.Folder)))) journal.Delete();
    }

    // ---- moving folders

    private bool MoveIn()
    {
        for (int i = 0; ; i++)
        {
            if (Workspace.Move(Swap.Space.New(Swap.Record.Folder), Swap.Space.Mod(Swap.Record.Folder))) return true;
            if (i == 2) return false;
            sleep(TimeSpan.FromMilliseconds(75));
        }
    }

    private void PutBackLater()
    {
        Swap.Phase = Phase.PuttingBack;
        Swap.NextTry = now() + Second;
        if (++Swap.Refusals == 1) Stuck?.Invoke(Swap.Record.Folder, UpdateProblem.FolderInUse);
    }

    /// <summary>One try, never waiting. Penumbra may still be compressing the new folder, so a refusal is expected.</summary>
    private void PutBack()
    {
        string folder = Swap.Record.Folder, target = Swap.Space.Mod(folder), old = Swap.Space.Old(folder);
        if (Theirs(target)) { AbandonListed(); return; }
        if (Directory.Exists(old))
        {
            bool theirs = TheirsAside(old);
            if (!Swap.Space.ToTrash(target)) { PutBackLater(); return; }
            step?.Invoke("new taken out");
            if (!theirs && penumbra.Usable && SameRoot() == true && IsListed() == true) Drop();
            if (!Workspace.Move(old, target)) { PutBackLater(); return; }
            step?.Invoke("old back");
            if (Theirs(target)) { AbandonListed(); return; }
        }
        Swap.Goal = Goal.OldReturns;
        Swap.Phase = Phase.WaitingForPenumbra;
        Swap.NextTry = now();
        if (penumbra.Usable) Tick();
    }

    // ---- Penumbra

    private static bool IsPenumbras(Exception e) => e is not (OutOfMemoryException or SwapStopped);

    private T Ask<T>(Func<T> ask, T otherwise)
    {
        try { return ask(); }
        catch (Exception e) when (IsPenumbras(e)) { log($"Penumbra: {e.Message}"); silent = true; return otherwise; }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>Null when Penumbra didn't say.</summary>
    private bool? SameRoot() => Ask(penumbra.ModRoot, null) is { Length: > 0 } root ? SamePath(root, Swap.Space.ModRoot) : null;

    /// <summary>Null when Penumbra didn't say.</summary>
    private bool? IsListed() => Ask<bool?>(() => penumbra.Mods().ContainsKey(Swap.Record.Folder), null);

    /// <summary>With the folder away, Penumbra forgets the mod and stores its settings by group name.</summary>
    private bool Drop()
    {
        Touching = Swap.Record.Folder;
        Ask(() => { penumbra.Reload(Swap.Record.Folder); return true; }, false);
        Touching = null;
        return IsListed() == false;
    }

    private bool Add()
    {
        Touching = Swap.Record.Folder;
        var time = Stopwatch.StartNew();
        bool returned = Ask(() => { penumbra.Add(Swap.Record.Folder); return true; }, false);
        Touching = null;
        log($"Penumbra added {Swap.Record.Folder} in {time.ElapsedMilliseconds} ms.");
        return returned && IsListed() == true;
    }

    // ---- settings

    private void StartRestoring()
    {
        Swap.Phase = Phase.Restoring;
        Swap.Restored.Clear();
        Swap.Placed = false;
        Swap.Restoring = Writes().GetEnumerator();
        Restore();
    }

    /// <summary>
    /// At most 2 ms a frame, and at least one write. When a file or Penumbra didn't answer, only the collections that
    /// failed are gone through again, so choices the player makes meanwhile in the others stay.
    /// </summary>
    private void Restore()
    {
        if (!penumbra.Usable) { Swap.Phase = Phase.WaitingForPenumbra; return; }
        var time = Stopwatch.StartNew();
        do
        {
            if (Swap.Restoring!.MoveNext()) { Swap.LastWrite = now(); continue; }
            if (Swap.Unanswered && ++Swap.Rounds < 30)
            {
                (Swap.NextTry, Swap.Restoring) = (now() + Second, Writes().GetEnumerator());
                return;
            }
            if (Swap.Unanswered) log($"{Swap.Record.Folder}: not every setting could be restored.");
            Swap.Phase = Phase.Finishing;
            step?.Invoke("restored");
            Finish();
            return;
        } while (time.ElapsedMilliseconds < 2);
    }

    /// <summary>Yields after each write.</summary>
    private IEnumerable<bool> Writes()
    {
        Swap.Unanswered = false;
        string folder = Swap.Record.Folder;
        if (!Swap.Placed && Swap.Record.ListPath.Length > 0)
        {
            // a refused name is final, but when Penumbra didn't answer the place is tried again
            silent = false;
            bool moved = RestoreListPlace(folder);
            Swap.Placed = !silent;
            Swap.Unanswered |= silent;
            if (moved) yield return true;
        }
        if (Swap.Record.Collections.Count == 0) yield break;
        List<ModGroup> groups;
        try { groups = ModGroups.Read(PackMeta.ReadShared(Path.Combine(Swap.Space.Mod(folder), "meta.json"))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            log($"{folder}: the options can't be read. {e.Message}");
            Swap.Unanswered = true;
            yield break;
        }
        if (Ask(penumbra.Collections, null) is not { } existing) { Swap.Unanswered = true; yield break; }
        bool any = false;
        foreach (var (id, was) in Swap.Record.Collections.Where(c => existing.Contains(c.Id) && !Swap.Restored.Contains(c.Id)))
        {
            any |= Swap.Unanswered;
            Swap.Unanswered = false;
            var (known, current) = Ask<(bool, ModSettings?)>(() => (true, penumbra.OwnSettings(id, folder)), (false, null));
            if (!known) { Swap.Unanswered = true; continue; }
            if (was == null)
            {
                if (current != null) { Do(() => penumbra.Inherit(id, folder)); yield return true; }
                if (!Swap.Unanswered) Swap.Restored.Add(id);
                continue;
            }
            if (current == null || current.Enabled != was.Enabled) { Do(() => penumbra.SetEnabled(id, folder, was.Enabled)); yield return true; }
            if (current == null || current.Priority != was.Priority) { Do(() => penumbra.SetPriority(id, folder, was.Priority)); yield return true; }
            foreach (var w in SettingsCarry.Plan(was.Options, groups, current?.Options ?? [])) { Do(() => penumbra.SetOptions(id, folder, w.Group, w.Options)); yield return true; }
            if (!Swap.Unanswered) Swap.Restored.Add(id);
        }
        Swap.Unanswered |= any;
    }

    private void Do(Action write) { if (!Ask(() => { write(); return true; }, false)) Swap.Unanswered = true; }

    /// <summary>Penumbra shows "/" in a mod's name as "\"; as it is, it would make a list folder.</summary>
    private static string Shown(string name) => name.Trim().Replace('/', '\\');

    /// <summary>
    /// Whether the list shows just the mod's name, also with the " (2)" of a second copy. Compared here because
    /// Penumbra's own flag for it means the opposite of its name.
    /// </summary>
    internal static bool IsDefaultName(string place, string name)
    {
        string shown = place[(place.LastIndexOf('/') + 1)..], plain = Shown(name);
        return shown == plain || (shown.StartsWith(plain + " (", StringComparison.Ordinal) && shown.EndsWith(')')
                                  && shown[(plain.Length + 2)..^1] is { Length: > 0 } n && n.All(char.IsAsciiDigit));
    }

    private bool RestoreListPlace(string folder)
    {
        var current = Ask(() => penumbra.ListPlace(folder), null);
        string saved = Swap.Record.ListPath, name = PackMeta.OfFolder(Swap.Space.Mod(folder))?.Name ?? "";
        if (!Swap.Record.ListNameIsDefault || name == Swap.Record.OldName)
        {
            if (current == saved || Set(saved)) return current != saved;
        }
        else
        {
            string place = saved[..(saved.LastIndexOf('/') + 1)] + Shown(name);
            for (int i = 1; i <= 20; i++)
            {
                string path = i == 1 ? place : $"{place} ({i})";
                if (current == path || Set(path)) return current != path;
            }
        }
        log($"{folder}: its place in Penumbra's list couldn't be restored.");
        return false;

        bool Set(string path) => Ask(() => penumbra.SetListPlace(folder, path), false);
    }

    // ---- the end

    private bool MarkSwapped()
    {
        if (Swap.Record.Stage == SwapStage.Swapped) return true;
        if (!journal.Save(Swap.Record with { Stage = SwapStage.Swapped }))
        {
            Swap.NextTry = now() + Second;
            if (++Swap.Refusals == 5) Stuck?.Invoke(Swap.Record.Folder, UpdateProblem.Disk);
            return false;
        }
        Swap.Record = Swap.Record with { Stage = SwapStage.Swapped };
        return true;
    }

    /// <summary>The hash is reported, and the old version thrown away, only once the disk says the new one stays.</summary>
    private void Finish()
    {
        var c = Swap;
        if (now() < c.NextTry) return;
        if (c.Goal == Goal.NewStays && !MarkSwapped()) return;
        if (!c.Reported)
        {
            c.Reported = true;
            if (c.Goal == Goal.LeaveAlone) Abandoned?.Invoke(c.Record);
            else if (c.Goal == Goal.OldReturns) Undone?.Invoke(c.Record.Folder, c.Cause);
            else Installed?.Invoke(c.Record);
            if (c.Goal != Goal.LeaveAlone) step?.Invoke("reported");
        }
        bool settled = c.Goal == Goal.LeaveAlone || now() - c.LastWrite >= KeepJournal;
        if (c.Goal != Goal.OldReturns && Directory.Exists(c.Space.Old(c.Record.Folder)))
        {
            if (!Swap.Space.ToTrash(Swap.Space.Old(Swap.Record.Folder)))
            {
                Swap.NextTry = now() + Second;
                // still in use long after: the settings are safe by now and must not come back at the next start
                if (settled && !Swap.Record.Restored && journal.Exists && journal.Save(Swap.Record with { Restored = true })) Swap.Record = Swap.Record with { Restored = true };
                return;
            }
            Discarded?.Invoke();
        }
        step?.Invoke("old in trash");
        if (!settled) return;
        End();
        if (current == null) step?.Invoke("journal gone");
    }
}

/// <summary>Tests throw this from a step to imitate the game closing.</summary>
public sealed class SwapStopped : Exception;

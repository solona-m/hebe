using System.Diagnostics;
using System.Text.Json;
using Hebe.Core;
using Hebe.Penumbra;

namespace Hebe.Updates;

public enum SwapStart
{
    Started,
    /// <summary>Penumbra didn't answer everything, or an earlier swap isn't finished. Nothing changed.</summary>
    Wait,
    /// <summary>Something has the mod's folder open. Nothing changed.</summary>
    InUse,
    /// <summary>The mod is gone, isn't an ordinary folder, or Heliosphere keeps it now. Nothing changed.</summary>
    NotOurs,
    /// <summary>The journal couldn't be written. Nothing changed.</summary>
    NoJournal,
    /// <summary>Something wrote into the folder a moment ago, maybe Heliosphere. Nothing changed; see <see cref="ModSwap.QuietAt"/>.</summary>
    NotQuiet,
    /// <summary>The pack lacks options the player uses and wasn't told of. Nothing changed; see <see cref="ModSwap.Missing"/>.</summary>
    LosesChoice,
}

/// <summary>Taking a mod of Solona's over from Heliosphere: the copy as it was scanned, the new pack's groups, and the losses the player agreed to.</summary>
public sealed record Move(HeliosphereCopy Copy, IReadOnlyList<ModGroup> Groups, IReadOnlyList<LostChoice> Agreed);

/// <summary>
/// Puts a new version in a mod's place: the whole folder is renamed away and the new one renamed in, and between the two
/// Penumbra drops the mod, then adds it. A plain reload isn't used because Penumbra throws when a pack has fewer groups
/// than before, which leaves the mod enabled but without effect (docs/adr/0002). Undoing a swap and recovering after a
/// crash go through the same routine. The journal, written before anything moves, has the last word on settings.
/// Game thread only; <see cref="Tick"/> every frame.
/// </summary>
/// <param name="step">For tests: called between steps, where a crash is imitated.</param>
public sealed class ModSwap(IPenumbra penumbra, SwapJournal journal, Func<DateTime> now, Action<string> log, Action<TimeSpan>? sleep = null, Action<string>? step = null)
{
    private enum Phase { Idle, PuttingBack, WaitingForPenumbra, Restoring, Finishing, Closing }

    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan KeepJournal = TimeSpan.FromSeconds(10);
    /// <summary>How long a folder of Heliosphere's making must have been left alone: it may be in the middle of an update.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(2);

    private readonly Action<TimeSpan> sleep = sleep ?? Thread.Sleep;
    private Phase phase;
    private SwapRecord? record;
    private Workspace? space;
    private IEnumerator<bool>? restoring;
    private readonly Queue<SwapRecord> leftovers = new();
    private readonly HashSet<Guid> restored = [];
    private bool onDisk, reported, undone, abandoned, unanswered, silent, placed;
    private int refusals, adds, rounds, closes, locked;
    private UpdateProblem cause;
    private DateTime nextTry, lastWrite;

    /// <summary>From the first rename until the journal is gone. No other swap starts meanwhile.</summary>
    public bool Busy => phase != Phase.Idle || journal.Exists;

    /// <summary>The mod whose own ModDeleted and ModAdded are Hebe's doing right now.</summary>
    public string? Touching { get; private set; }

    /// <summary>After <see cref="SwapStart.NotQuiet"/>: when to try again.</summary>
    public DateTime QuietAt { get; private set; }
    /// <summary>After <see cref="SwapStart.LosesChoice"/>: everything the pack has no place for, by exact name.</summary>
    public IReadOnlyList<LostChoice> Missing { get; private set; } = [];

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

    public SwapStart Start(Workspace workspace, string folder, PackMeta pack, Offer offer, Move? move = null)
    {
        if (Busy) return SwapStart.Wait;
        string target = workspace.Mod(folder);
        SwapRecord r;
        bool mustBeQuiet = move != null || OtherManagers.HasPrefix(target);
        try
        {
            if (!penumbra.Mods().TryGetValue(folder, out _) || !Directory.Exists(target)) return SwapStart.NotOurs;
            var installed = PackMeta.OfFolder(target);
            if (Workspace.IsLink(target) || (move == null ? OtherManagers.IsManaged(target, installed?.Website) : OtherManagers.SolonasCopy(target) != move.Copy)) return SwapStart.NotOurs;
            var place = penumbra.ListPlace(folder);
            var saved = penumbra.Collections().Select(c => new SavedCollection(c, penumbra.OwnSettings(c, folder))).ToList();
            if (move != null)
            {
                Missing = saved.Where(c => c.Settings != null).SelectMany(c => SettingsCarry.Lost(c.Settings!.Options, move.Groups)).Distinct().ToList();
                if (Missing.Except(move.Agreed).Any()) return SwapStart.LosesChoice;
            }
            string name = installed?.Name ?? "";
            r = new SwapRecord(workspace.ModRoot, folder, SwapStage.Swapping, offer.Sha256, name, pack.Version, place, IsDefaultName(place, name), saved)
                { HeliosphereId = move?.Copy.Id, MarkerSha = move?.Copy.MarkerSha, Source = offer.Source, Key = offer.Key };
        }
        catch (Exception e) when (IsPenumbras(e))
        {
            log($"Penumbra didn't answer before the update of {folder}: {e.Message}");
            return SwapStart.Wait;
        }
        if (mustBeQuiet && !IsQuiet(target)) return SwapStart.NotQuiet;
        if (!workspace.ToTrash(workspace.Old(folder))) return SwapStart.InUse;
        if (!journal.Save(r)) return SwapStart.NoJournal;
        Begin(r, workspace);
        step?.Invoke("journal written");
        if (!Workspace.Move(target, workspace.Old(folder)))
        {
            End();
            return SwapStart.InUse;
        }
        step?.Invoke("old set aside");
        // Heliosphere took the mod over, or updated it, in the last moment
        bool taken = move == null ? OtherManagers.HasMarker(workspace.Old(folder)) : OtherManagers.SolonasCopy(workspace.Old(folder)) != move.Copy;
        if (taken || (mustBeQuiet && !IsQuiet(workspace.Old(folder))))
        {
            if (Workspace.Move(workspace.Old(folder), target)) End(); else PutBackLater();
            return taken ? SwapStart.NotOurs : SwapStart.NotQuiet;
        }
        cause = UpdateProblem.PenumbraSilent;
        if (!Drop()) { PutBack(); return SwapStart.Started; }
        step?.Invoke("dropped");
        if (!MoveIn()) { cause = UpdateProblem.FolderInUse; PutBack(); return SwapStart.Started; }
        step?.Invoke("new in place");
        // the folder was checked before it was moved, so a meta.json that can't be read this moment is no reason to go back
        silent = false;
        if (!Add() || (PackMeta.OfFolder(target) is { } loaded && loaded.Version != pack.Version))
        {
            // only when Penumbra answered and still doesn't list it is the pack to blame
            cause = silent ? UpdateProblem.PenumbraSilent : UpdateProblem.PenumbraRefused;
            PutBack();
            return SwapStart.Started;
        }
        step?.Invoke("added");
        MarkSwapped();
        step?.Invoke("swapped");
        StartRestoring();
        return SwapStart.Started;
    }

    private bool IsQuiet(string path)
    {
        QuietAt = Workspace.LastWritten(path, now()) + Quiet;
        return QuietAt <= now();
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
        cause = UpdateProblem.PenumbraSilent;
        bool here = Directory.Exists(ws.Mod(r.Folder)), old = Directory.Exists(ws.Old(r.Folder));
        // Heliosphere's now, removed after the update, or done but for the tidying; without a journal, a mod in its place stays
        if (Theirs(ws.Mod(r.Folder)) || (!here && (r.Stage == SwapStage.Swapped || !old)) || r.Restored || (!journaled && here)) { Abandon(); return; }
        if (r.Stage == SwapStage.Swapping && old) { PutBack(); return; }
        onDisk = r.Stage == SwapStage.Swapped;
        undone = r.Stage == SwapStage.Swapping;
        phase = Phase.WaitingForPenumbra;
    }

    public void Tick()
    {
        if (phase == Phase.Idle || record == null || space == null || now() < nextTry) return;
        switch (phase)
        {
            case Phase.PuttingBack:
                PutBack();
                break;
            case Phase.WaitingForPenumbra when penumbra.Usable:
                if (SameRoot() is not { } same) nextTry = now() + Second;
                else if (!same) phase = Phase.Finishing;   // another mod folder now: nothing to restore there
                else if (IsListed() == true || Add()) { if (abandoned) Abandon(); else StartRestoring(); }
                else if (++adds >= 5) { log($"Penumbra won't list {record.Folder}."); phase = Phase.Finishing; }
                else nextTry = now() + Second;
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

    private void Begin(SwapRecord r, Workspace ws)
    {
        (record, space, restoring, onDisk, reported, undone, abandoned, refusals, adds, rounds, closes) = (r, ws, null, false, false, false, false, 0, 0, 0, 0);
        nextTry = lastWrite = now();
    }

    /// <summary>Over only when the journal is gone: one left behind would bring old settings back at the next start.</summary>
    private void End()
    {
        Touching = null;
        if (!journal.Delete())
        {
            (phase, nextTry) = (Phase.Closing, now() + Second);
            if (++closes == 30) Stuck?.Invoke(record!.Folder, UpdateProblem.Disk);
            return;
        }
        phase = Phase.Idle;
        (record, restoring) = (null, null);
        NextLeftover();
    }

    /// <summary>Nothing of this swap is to be put back or restored: only what is set aside goes.</summary>
    private void Abandon()
    {
        (abandoned, phase) = (true, Phase.Finishing);
        Finish();
    }

    /// <summary>The same, for a mod that is in its place but may be missing from Penumbra's list.</summary>
    private void AbandonListed()
    {
        (abandoned, phase, nextTry) = (true, Phase.WaitingForPenumbra, now());
        if (penumbra.Usable) Tick();
    }

    /// <summary>
    /// Whether the folder in the mod's place is Heliosphere's. The marker itself, not "can't be read": this decides what
    /// is thrown away. A mod being moved has a marker of its own, which counts only while its folder can't be anything
    /// but the old one: not swapped, and nothing set aside. Otherwise even the same marker means Heliosphere put its copy back.
    /// </summary>
    private bool Theirs(string target) =>
        HasMarkerFile(target) && !(record is { Stage: SwapStage.Swapping, MarkerSha: { } own } && !Directory.Exists(space!.Old(record.Folder)) && OtherManagers.MarkerSha(target) == own);

    /// <summary>The same for the version set aside, where the mod's own marker is expected.</summary>
    private bool TheirsAside(string old) => HasMarkerFile(old) && (record!.MarkerSha is not { } own || OtherManagers.MarkerSha(old) != own);

    private static bool HasMarkerFile(string folder) => File.Exists(Path.Combine(folder, OtherManagers.HeliosphereFile));

    /// <summary>When Hebe is turned off: a swap whose settings are back needs no second round at the next start.</summary>
    public void Close()
    {
        if (phase == Phase.Closing || (phase == Phase.Finishing && reported && !Directory.Exists(space!.Old(record!.Folder)))) journal.Delete();
    }

    // ---- moving folders

    private bool MoveIn()
    {
        for (int i = 0; ; i++)
        {
            if (Workspace.Move(space!.New(record!.Folder), space.Mod(record.Folder))) return true;
            if (i == 2) return false;
            sleep(TimeSpan.FromMilliseconds(75));
        }
    }

    private void PutBackLater()
    {
        phase = Phase.PuttingBack;
        nextTry = now() + Second;
        if (++refusals == 1) Stuck?.Invoke(record!.Folder, UpdateProblem.FolderInUse);
    }

    /// <summary>One try, never waiting. Penumbra may still be compressing the new folder, so a refusal is expected.</summary>
    private void PutBack()
    {
        string folder = record!.Folder, target = space!.Mod(folder), old = space.Old(folder);
        if (Theirs(target)) { AbandonListed(); return; }
        if (Directory.Exists(old))
        {
            bool theirs = TheirsAside(old);
            if (!space.ToTrash(target)) { PutBackLater(); return; }
            step?.Invoke("new taken out");
            if (!theirs && penumbra.Usable && SameRoot() == true && IsListed() == true) Drop();
            if (!Workspace.Move(old, target)) { PutBackLater(); return; }
            step?.Invoke("old back");
            if (Theirs(target)) { AbandonListed(); return; }
        }
        undone = true;
        phase = Phase.WaitingForPenumbra;
        nextTry = now();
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
    private bool? SameRoot() => Ask(penumbra.ModRoot, null) is { Length: > 0 } root ? SamePath(root, space!.ModRoot) : null;

    /// <summary>Null when Penumbra didn't say.</summary>
    private bool? IsListed() => Ask<bool?>(() => penumbra.Mods().ContainsKey(record!.Folder), null);

    /// <summary>With the folder away, Penumbra forgets the mod and stores its settings by group name.</summary>
    private bool Drop()
    {
        Touching = record!.Folder;
        Ask(() => { penumbra.Reload(record.Folder); return true; }, false);
        Touching = null;
        return IsListed() == false;
    }

    private bool Add()
    {
        Touching = record!.Folder;
        var time = Stopwatch.StartNew();
        bool returned = Ask(() => { penumbra.Add(record.Folder); return true; }, false);
        Touching = null;
        log($"Penumbra added {record.Folder} in {time.ElapsedMilliseconds} ms.");
        return returned && IsListed() == true;
    }

    // ---- settings

    private void StartRestoring()
    {
        phase = Phase.Restoring;
        restored.Clear();
        placed = false;
        restoring = Writes().GetEnumerator();
        Restore();
    }

    /// <summary>
    /// At most 2 ms a frame, and at least one write. When a file or Penumbra didn't answer, only the collections that
    /// failed are gone through again, so choices the player makes meanwhile in the others stay.
    /// </summary>
    private void Restore()
    {
        if (!penumbra.Usable) { phase = Phase.WaitingForPenumbra; return; }
        var time = Stopwatch.StartNew();
        do
        {
            if (restoring!.MoveNext()) { lastWrite = now(); continue; }
            if (unanswered && ++rounds < 30)
            {
                (nextTry, restoring) = (now() + Second, Writes().GetEnumerator());
                return;
            }
            if (unanswered) log($"{record!.Folder}: not every setting could be restored.");
            phase = Phase.Finishing;
            step?.Invoke("restored");
            Finish();
            return;
        } while (time.ElapsedMilliseconds < 2);
    }

    /// <summary>Yields after each write.</summary>
    private IEnumerable<bool> Writes()
    {
        unanswered = false;
        string folder = record!.Folder;
        if (!placed && record.ListPath.Length > 0)
        {
            // a refused name is final, but when Penumbra didn't answer the place is tried again
            silent = false;
            bool moved = RestoreListPlace(folder);
            placed = !silent;
            unanswered |= silent;
            if (moved) yield return true;
        }
        if (record.Collections.Count == 0) yield break;
        List<ModGroup> groups;
        try { groups = ModGroups.Read(PackMeta.ReadShared(Path.Combine(space!.Mod(folder), "meta.json"))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            log($"{folder}: the options can't be read. {e.Message}");
            unanswered = true;
            yield break;
        }
        if (Ask(penumbra.Collections, null) is not { } existing) { unanswered = true; yield break; }
        bool any = false;
        foreach (var (id, was) in record.Collections.Where(c => existing.Contains(c.Id) && !restored.Contains(c.Id)))
        {
            any |= unanswered;
            unanswered = false;
            var (known, current) = Ask<(bool, ModSettings?)>(() => (true, penumbra.OwnSettings(id, folder)), (false, null));
            if (!known) { unanswered = true; continue; }
            if (was == null)
            {
                if (current != null) { Do(() => penumbra.Inherit(id, folder)); yield return true; }
                if (!unanswered) restored.Add(id);
                continue;
            }
            if (current == null || current.Enabled != was.Enabled) { Do(() => penumbra.SetEnabled(id, folder, was.Enabled)); yield return true; }
            if (current == null || current.Priority != was.Priority) { Do(() => penumbra.SetPriority(id, folder, was.Priority)); yield return true; }
            foreach (var w in SettingsCarry.Plan(was.Options, groups, current?.Options ?? [])) { Do(() => penumbra.SetOptions(id, folder, w.Group, w.Options)); yield return true; }
            if (!unanswered) restored.Add(id);
        }
        unanswered |= any;
    }

    private void Do(Action write) { if (!Ask(() => { write(); return true; }, false)) unanswered = true; }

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
        string saved = record!.ListPath, name = PackMeta.OfFolder(space!.Mod(folder))?.Name ?? "";
        if (!record.ListNameIsDefault || name == record.OldName)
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
        if (onDisk) return true;
        if (!journal.Save(record! with { Stage = SwapStage.Swapped }))
        {
            nextTry = now() + Second;
            if (++refusals == 5) Stuck?.Invoke(record!.Folder, UpdateProblem.Disk);
            return false;
        }
        record = record! with { Stage = SwapStage.Swapped };
        return onDisk = true;
    }

    /// <summary>The hash is reported, and the old version thrown away, only once the disk says the new one stays.</summary>
    private void Finish()
    {
        if (now() < nextTry) return;
        if (!abandoned)
        {
            if (!undone && !MarkSwapped()) return;
            if (!reported)
            {
                reported = true;
                if (undone) Undone?.Invoke(record!.Folder, cause); else Installed?.Invoke(record!);
                step?.Invoke("reported");
            }
        }
        else if (!reported)
        {
            reported = true;
            Abandoned?.Invoke(record!);
        }
        bool settled = abandoned || now() - lastWrite >= KeepJournal;
        if ((abandoned || !undone) && Directory.Exists(space!.Old(record!.Folder)))
        {
            if (!space.ToTrash(space.Old(record.Folder)))
            {
                nextTry = now() + Second;
                // still in use long after: the settings are safe by now and must not come back at the next start
                if (settled && !record.Restored && journal.Exists && journal.Save(record with { Restored = true })) record = record with { Restored = true };
                return;
            }
            Discarded?.Invoke();
        }
        step?.Invoke("old in trash");
        if (!settled) return;
        End();
        if (phase == Phase.Idle) step?.Invoke("journal gone");
    }
}

/// <summary>Tests throw this from a step to imitate the game closing.</summary>
public sealed class SwapStopped : Exception;

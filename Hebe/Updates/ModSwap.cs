using System.Diagnostics;
using System.Text.Json;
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
}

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
    private enum Phase { Idle, PuttingBack, WaitingForPenumbra, Restoring, Finishing }

    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan KeepJournal = TimeSpan.FromSeconds(10);

    private readonly Action<TimeSpan> sleep = sleep ?? Thread.Sleep;
    private Phase phase;
    private SwapRecord? record;
    private Workspace? space;
    private IEnumerator<bool>? restoring;
    private bool onDisk, reported, undone;
    private int refusals, adds;
    private DateTime nextTry, lastWrite;

    /// <summary>From the first rename until the journal is gone. No other swap starts meanwhile.</summary>
    public bool Busy => phase != Phase.Idle || journal.Exists;

    /// <summary>The mod whose own ModDeleted and ModAdded are Hebe's doing right now.</summary>
    public string? Touching { get; private set; }

    /// <summary>The new version is in, and that is on disk: (folder, the feed's hash).</summary>
    public event Action<string, string>? Installed;
    /// <summary>The old version is back.</summary>
    public event Action<string>? Undone;
    /// <summary>The mod's folder is in use and Hebe keeps trying.</summary>
    public event Action<string>? Stuck;

    public SwapStart Start(Workspace workspace, string folder, PackMeta pack, string feedSha)
    {
        if (Busy) return SwapStart.Wait;
        string target = workspace.Mod(folder);
        SwapRecord r;
        try
        {
            if (!penumbra.Mods().TryGetValue(folder, out _) || !Directory.Exists(target)) return SwapStart.NotOurs;
            if (Workspace.IsLink(target) || OtherManagers.IsManaged(target)) return SwapStart.NotOurs;
            var place = penumbra.ListPlace(folder);
            var saved = penumbra.Collections().Select(c => new SavedCollection(c, penumbra.OwnSettings(c, folder))).ToList();
            string name = PackMeta.OfFolder(target)?.Name ?? "";
            r = new SwapRecord(workspace.ModRoot, folder, SwapStage.Swapping, feedSha, name, pack.Version, place, IsDefaultName(place, name), saved);
        }
        catch (Exception e) when (IsPenumbras(e))
        {
            log($"Penumbra didn't answer before the update of {folder}: {e.Message}");
            return SwapStart.Wait;
        }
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
        if (OtherManagers.HasMarker(workspace.Old(folder)))   // Heliosphere took the mod over in the last moment
        {
            if (Workspace.Move(workspace.Old(folder), target)) End(); else PutBackLater();
            return SwapStart.NotOurs;
        }
        if (!Drop()) { PutBack(); return SwapStart.Started; }
        step?.Invoke("dropped");
        if (!MoveIn()) { PutBack(); return SwapStart.Started; }
        step?.Invoke("new in place");
        if (!Add() || PackMeta.OfFolder(target)?.Version != pack.Version) { PutBack(); return SwapStart.Started; }
        step?.Invoke("added");
        MarkSwapped();
        step?.Invoke("swapped");
        StartRestoring();
        return SwapStart.Started;
    }

    /// <summary>
    /// After a start: finishes or undoes what the journal and .hebe say was going on. The folders are put right even
    /// without Penumbra. False when nobody can say yet where the mods are.
    /// </summary>
    public bool Recover()
    {
        var r = journal.Load();
        string? root = r?.ModRoot;
        if (root == null && penumbra.Usable) root = Ask(penumbra.ModRoot, null);
        if (string.IsNullOrEmpty(root)) return !journal.Exists && penumbra.Usable;
        var ws = new Workspace(root);
        foreach (var name in ws.SetAside())
            if (name != r?.Folder)
            {
                if (!Directory.Exists(ws.Mod(name))) Workspace.Move(ws.Old(name), ws.Mod(name));
                else ws.ToTrash(ws.Old(name));
            }
        if (r == null) { journal.Delete(); return true; }

        Begin(r, ws);
        bool here = Directory.Exists(ws.Mod(r.Folder)), old = Directory.Exists(ws.Old(r.Folder));
        if ((here && OtherManagers.HasMarker(ws.Mod(r.Folder))) || (!here && (r.Stage == SwapStage.Swapped || !old)))
        {
            // Heliosphere's now, or removed after the update: never put anything back
            ws.ToTrash(ws.Old(r.Folder));
            End();
            return true;
        }
        if (r.Stage == SwapStage.Swapping && old) { PutBack(); return true; }
        onDisk = r.Stage == SwapStage.Swapped;
        undone = r.Stage == SwapStage.Swapping;
        phase = Phase.WaitingForPenumbra;
        return true;
    }

    public void Tick()
    {
        if (phase == Phase.Idle || record == null || space == null) return;
        switch (phase)
        {
            case Phase.PuttingBack when now() >= nextTry:
                PutBack();
                break;
            case Phase.WaitingForPenumbra when now() >= nextTry && penumbra.Usable:
                if (!SameRoot()) { phase = Phase.Finishing; break; }   // another mod folder now: nothing to restore there
                if (IsListed() || Add()) StartRestoring();
                else if (++adds >= 5) { log($"Penumbra won't list {record.Folder}."); phase = Phase.Finishing; }
                else nextTry = now() + Second;
                break;
            case Phase.Restoring:
                Restore();
                break;
            case Phase.Finishing:
                Finish();
                break;
        }
    }

    private void Begin(SwapRecord r, Workspace ws)
    {
        (record, space, restoring, onDisk, reported, undone, refusals, adds) = (r, ws, null, false, false, false, 0, 0);
        nextTry = lastWrite = now();
    }

    private void End()
    {
        journal.Delete();
        phase = Phase.Idle;
        (record, restoring, Touching) = (null, null, null);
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
        if (++refusals == 1) Stuck?.Invoke(record!.Folder);
    }

    /// <summary>One try, never waiting. Penumbra may still be compressing the new folder, so a refusal is expected.</summary>
    private void PutBack()
    {
        string folder = record!.Folder, target = space!.Mod(folder), old = space.Old(folder);
        if (Directory.Exists(old))
        {
            if (!space.ToTrash(target)) { PutBackLater(); return; }
            step?.Invoke("new taken out");
            if (penumbra.Usable && SameRoot() && IsListed()) Drop();
            if (!Workspace.Move(old, target)) { PutBackLater(); return; }
            step?.Invoke("old back");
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
        catch (Exception e) when (IsPenumbras(e)) { log($"Penumbra: {e.Message}"); return otherwise; }
    }

    private bool SameRoot() => Ask(penumbra.ModRoot, null) is { } root
                               && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(space!.ModRoot)), StringComparison.OrdinalIgnoreCase);

    private bool IsListed() => Ask(() => penumbra.Mods().ContainsKey(record!.Folder), false);

    /// <summary>With the folder away, Penumbra forgets the mod and stores its settings by group name.</summary>
    private bool Drop()
    {
        Touching = record!.Folder;
        Ask(() => { penumbra.Reload(record.Folder); return true; }, false);
        Touching = null;
        return Ask(() => !penumbra.Mods().ContainsKey(record.Folder), false);
    }

    private bool Add()
    {
        Touching = record!.Folder;
        var time = Stopwatch.StartNew();
        bool returned = Ask(() => { penumbra.Add(record.Folder); return true; }, false);
        Touching = null;
        log($"Penumbra added {record.Folder} in {time.ElapsedMilliseconds} ms.");
        return returned && IsListed();
    }

    // ---- settings

    private void StartRestoring()
    {
        phase = Phase.Restoring;
        restoring = Writes().GetEnumerator();
        Restore();
    }

    /// <summary>At most 2 ms a frame, and at least one write.</summary>
    private void Restore()
    {
        var time = Stopwatch.StartNew();
        do
        {
            if (restoring!.MoveNext()) { lastWrite = now(); continue; }
            phase = Phase.Finishing;
            step?.Invoke("restored");
            Finish();
            return;
        } while (time.ElapsedMilliseconds < 2);
    }

    /// <summary>Yields after each write.</summary>
    private IEnumerable<bool> Writes()
    {
        string folder = record!.Folder;
        if (RestoreListPlace(folder)) yield return true;
        List<ModGroup> groups;
        try { groups = ModGroups.Read(File.ReadAllText(Path.Combine(space!.Mod(folder), "meta.json"))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            log($"{folder}: the options can't be read, so they stay as Penumbra kept them. {e.Message}");
            yield break;
        }
        foreach (var (id, was) in record.Collections)
        {
            var (known, current) = Ask<(bool, ModSettings?)>(() => (true, penumbra.OwnSettings(id, folder)), (false, null));
            if (!known) continue;   // the collection is gone
            if (was == null)
            {
                if (current != null) { Do(() => penumbra.Inherit(id, folder)); yield return true; }
                continue;
            }
            if (current == null || current.Enabled != was.Enabled) { Do(() => penumbra.SetEnabled(id, folder, was.Enabled)); yield return true; }
            if (current == null || current.Priority != was.Priority) { Do(() => penumbra.SetPriority(id, folder, was.Priority)); yield return true; }
            foreach (var w in SettingsCarry.Plan(was.Options, groups, current?.Options ?? [])) { Do(() => penumbra.SetOptions(id, folder, w.Group, w.Options)); yield return true; }
        }
    }

    private void Do(Action write) => Ask(() => { write(); return true; }, false);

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
            if (++refusals == 5) Stuck?.Invoke(record!.Folder);
            return false;
        }
        record = record! with { Stage = SwapStage.Swapped };
        return onDisk = true;
    }

    /// <summary>The hash is reported, and the old version thrown away, only once the disk says the new one stays.</summary>
    private void Finish()
    {
        if (now() < nextTry) return;
        if (!undone && !MarkSwapped()) return;
        if (!reported)
        {
            reported = true;
            if (undone) Undone?.Invoke(record!.Folder); else Installed?.Invoke(record!.Folder, record.FeedSha);
            step?.Invoke("reported");
        }
        if (!undone && !space!.ToTrash(space.Old(record!.Folder))) { nextTry = now() + Second; return; }
        step?.Invoke("old in trash");
        if (now() - lastWrite < KeepJournal) return;
        End();
        step?.Invoke("journal gone");
    }
}

/// <summary>Tests throw this from a step to imitate the game closing.</summary>
public sealed class SwapStopped : Exception;

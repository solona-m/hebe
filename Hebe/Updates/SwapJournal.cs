using System.Text.Json;
using Hebe.Penumbra;

namespace Hebe.Updates;

public enum SwapStage
{
    /// <summary>The old version is still the one to go back to.</summary>
    Swapping,
    /// <summary>The new version is in and loaded; the old one is never put back.</summary>
    Swapped,
}

/// <summary>A collection's settings before the swap; null settings mean it had none of its own.</summary>
public sealed record SavedCollection(Guid Id, ModSettings? Settings);

/// <summary>Everything needed to finish or undo a swap after a crash.</summary>
public sealed record SwapRecord(string ModRoot, string Folder, SwapStage Stage, string FeedSha, string OldName, string NewVersion, string ListPath,
                                bool ListNameIsDefault, List<SavedCollection> Collections)
{
    /// <summary>The settings are back and Penumbra had time to save them: a later start only tidies up.</summary>
    public bool Restored { get; init; }

    /// <summary>For a mod moved from Heliosphere: Heliosphere's ID of it, and the hash of the marker the old folder has.</summary>
    public string? HeliosphereId { get; init; }
    public string? MarkerSha { get; init; }

    /// <summary>The site the pack is from, and its name there. Null in a journal of 2612.32 or older, when there was only one site.</summary>
    public string? Source { get; init; }
    public string? Key { get; init; }

    /// <summary>The names are used as paths, so a record from a damaged file must not lead anywhere else.</summary>
    public bool IsSane() => ModRoot is { Length: > 0 } && Path.IsPathFullyQualified(ModRoot) && Folder != null && PackPaths.IsFolderIn(ModRoot, Folder)
                            && FeedSha != null && OldName != null && NewVersion != null && ListPath != null && Collections != null && Enum.IsDefined(Stage)
                            && Collections.All(c => c != null && (c.Settings == null || (c.Settings.Options != null && c.Settings.Options.Values.All(o => o != null))));
}

public enum JournalState { None, Good, Damaged, InUse }

/// <summary>The one journal file. A write is flushed to disk before it replaces the old one, so a failed write changes nothing.</summary>
public sealed class SwapJournal(string file)
{
    public bool Exists => File.Exists(file);

    public bool Save(SwapRecord record)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var next = file + ".new";
            using (var fs = new FileStream(next, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, record);
                fs.Flush(true);
            }
            File.Move(next, file, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>A file that is only in use is <see cref="JournalState.InUse"/>, never taken for damaged: it holds the player's settings.</summary>
    public (JournalState State, SwapRecord? Record) Load()
    {
        if (!Exists) return (JournalState.None, null);
        try
        {
            return JsonSerializer.Deserialize<SwapRecord>(File.ReadAllBytes(file)) is { } r && r.IsSane() ? (JournalState.Good, r) : (JournalState.Damaged, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (JournalState.InUse, null); }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException) { return (JournalState.Damaged, null); }
    }

    public bool Delete()
    {
        try { File.Delete(file); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

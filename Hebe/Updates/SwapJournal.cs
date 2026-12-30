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
    /// <summary>The names are used as paths, so a record from a damaged file must not lead anywhere else.</summary>
    public bool IsSane() => ModRoot is { Length: > 0 } && Path.IsPathFullyQualified(ModRoot) && Folder != null && PackPaths.Safe(Folder) == Folder && !Folder.Contains('\\')
                            && FeedSha != null && OldName != null && NewVersion != null && ListPath != null && Collections != null && Enum.IsDefined(Stage)
                            && Collections.All(c => c != null && (c.Settings == null || (c.Settings.Options != null && c.Settings.Options.Values.All(o => o != null))));
}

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

    /// <summary>Null when there is none, or it can't be read or trusted.</summary>
    public SwapRecord? Load()
    {
        try { return JsonSerializer.Deserialize<SwapRecord>(File.ReadAllBytes(file)) is { } r && r.IsSane() ? r : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    public bool Delete()
    {
        try { File.Delete(file); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

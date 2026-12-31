namespace Hebe.Updates;

/// <summary>
/// The hidden .hebe folder in the mod folder. "tmp" is being unpacked, "new" is complete, "old" is a whole version set
/// aside, and "trash" is being deleted. Files are only ever deleted inside "trash" and "tmp", so whatever is in "old" is whole.
/// </summary>
public sealed class Workspace(string modRoot)
{
    public string ModRoot { get; } = modRoot;
    public const string FolderName = ".hebe";
    private string Root => Path.Combine(ModRoot, FolderName);
    public string Mod(string folder) => Path.Combine(ModRoot, folder);
    public string Tmp(string folder) => Path.Combine(Root, "tmp", folder);
    public string New(string folder) => Path.Combine(Root, "new", folder);
    public string Old(string folder) => Path.Combine(Root, "old", folder);

    /// <summary>Hidden before anything goes in, since Penumbra reads every visible folder as a mod.</summary>
    public void Create()
    {
        var dir = Directory.CreateDirectory(Root);
        dir.Attributes |= FileAttributes.Hidden;
        foreach (var sub in new[] { "tmp", "new", "old", "trash" }) Directory.CreateDirectory(Path.Combine(Root, sub));
    }

    public IEnumerable<string> SetAside() => Names("old");

    /// <summary>Renames a folder. False when something has it open or it can't be done.</summary>
    public static bool Move(string from, string to)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            Directory.Move(from, to);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public bool ToTrash(string path) => !Directory.Exists(path) || Move(path, Path.Combine(Root, "trash", Guid.NewGuid().ToString("N")));

    /// <summary>Deletes what is in "trash", and with <paramref name="staged"/> what a stopped download left. Slow: not on the game thread.</summary>
    public void Clean(bool staged)
    {
        foreach (var sub in staged ? new[] { "trash", "tmp", "new" } : ["trash"])
            try
            {
                foreach (var e in new DirectoryInfo(Path.Combine(Root, sub)).EnumerateFileSystemInfos())
                    try { if (e is DirectoryInfo d) d.Delete(true); else e.Delete(); }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Takes .hebe away when nothing is left in it.</summary>
    public void RemoveIfEmpty()
    {
        try
        {
            if (!Directory.Exists(Root) || Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).Any() || SetAside().Any()) return;
            foreach (var sub in new[] { "tmp", "new", "old", "trash" })
                if (Directory.Exists(Path.Combine(Root, sub))) Directory.Delete(Path.Combine(Root, sub));
            Directory.Delete(Root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// When anything in the folder was last written, up to <paramref name="now"/>: a date in the future says nothing. A
    /// folder that can't be read through counts as written now.
    /// </summary>
    public static DateTime LastWritten(string path, DateTime now)
    {
        try
        {
            var root = new DirectoryInfo(path);
            return root.EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 })
                       .Prepend(root).Select(e => e.LastWriteTimeUtc).Where(t => t <= now).DefaultIfEmpty(DateTime.MinValue).Max();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return now; }
    }

    public static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    private List<string> Names(string sub)
    {
        try { return Directory.EnumerateDirectories(Path.Combine(Root, sub)).Select(d => Path.GetFileName(d)!).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}

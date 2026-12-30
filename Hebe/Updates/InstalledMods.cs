using System.Collections.Concurrent;

namespace Hebe.Updates;

/// <summary>Reads the mods' meta.json files, off the game thread, and again only when a file changed. Heliosphere's mods never get in.</summary>
public sealed class InstalledMods
{
    private readonly ConcurrentDictionary<string, (long Size, DateTime Written, InstalledMod Mod)> cache = new(StringComparer.Ordinal);

    public Dictionary<string, InstalledMod> Read(string modRoot, IReadOnlyCollection<string> folders)
    {
        var found = new Dictionary<string, InstalledMod>(StringComparer.Ordinal);
        foreach (var folder in folders)
        {
            var path = Path.Combine(modRoot, folder);
            if (OtherManagers.IsManaged(path)) continue;
            try
            {
                var file = new FileInfo(Path.Combine(path, "meta.json"));
                if (!file.Exists) continue;
                if (cache.TryGetValue(path, out var known) && known.Size == file.Length && known.Written == file.LastWriteTimeUtc) { found[folder] = known.Mod; continue; }
                if (PackMeta.OfFolder(path) is not { } meta) continue;
                var mod = new InstalledMod(folder, meta.Name, meta.Author, meta.Version, meta.Website);
                cache[path] = (file.Length, file.LastWriteTimeUtc, mod);
                found[folder] = mod;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }
}

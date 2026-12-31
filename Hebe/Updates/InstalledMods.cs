using System.Collections.Concurrent;
using Hebe.Core;

namespace Hebe.Updates;

/// <summary>Reads the mods' meta.json files, off the game thread, and again only when a file changed. Of Heliosphere's mods only those by a site's own author get in, as copies.</summary>
public sealed class InstalledMods(UpdateSources sources)
{
    private readonly OtherManagers managers = new(sources);
    private readonly ConcurrentDictionary<string, (long Size, DateTime Written, InstalledMod Mod)> cache = new(StringComparer.Ordinal);

    public Dictionary<string, InstalledMod> Read(string modRoot, IReadOnlyCollection<string> folders)
    {
        var found = new Dictionary<string, InstalledMod>(StringComparer.Ordinal);
        foreach (var folder in folders)
        {
            var path = Path.Combine(modRoot, folder);
            if (Workspace.IsLink(path)) continue;   // never swapped, so never offered
            // read every time: Heliosphere can take a mod over without touching its meta.json
            HeliosphereCopy? copy = null;
            if (OtherManagers.HasMarker(path) && (copy = managers.OwnCopy(path)) == null) continue;
            try
            {
                var file = new FileInfo(Path.Combine(path, "meta.json"));
                if (!file.Exists) continue;
                if (cache.TryGetValue(path, out var known) && known.Size == file.Length && known.Written == file.LastWriteTimeUtc) { Keep(known.Mod); continue; }
                if (PackMeta.OfFolder(path) is not { } meta) continue;
                var mod = new InstalledMod(folder, meta.Name, meta.Author, meta.Version, meta.Website);
                cache[path] = (file.Length, file.LastWriteTimeUtc, mod);
                Keep(mod);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

            void Keep(InstalledMod mod) { if (copy != null || !OtherManagers.HasPrefix(path) || sources.ByWebsite(mod.Website) != null) found[folder] = mod with { Heliosphere = copy }; }
        }
        return found;
    }
}

using System.Text.Json;
using System.Text.RegularExpressions;
using Hebe.Penumbra;
using Hebe.Settings;
using Hebe.Updates;

namespace Hebe.TestHarness;

/// <summary>The mods the harness made. Each is in the ledger before it exists, and only what the ledger names is ever deleted. Game thread only.</summary>
/// <param name="delete">Penumbra's own delete.</param>
internal sealed partial class QaMods(string configFolder, IPenumbra penumbra, Action<string> delete)
{
    private sealed class Ledger
    {
        /// <summary>Penumbra's mod folder at the time.</summary>
        public string? Root { get; set; }
        public List<string> Mods { get; set; } = [];
        /// <summary>The pictures setting from before, from the first change on.</summary>
        public bool? ShowPictures { get; set; }
    }

    [GeneratedRegex(@"^Hebe QA [A-Za-z0-9 _-]{0,59}[A-Za-z0-9_-]\z")] private static partial Regex Shape();
    public static bool IsQaName(string name) => Shape().IsMatch(name);

    private readonly string file = Path.Combine(configFolder, "test-harness.ledger.json");
    /// <summary>Read by the QA sites off the game thread, so it is replaced and never changed.</summary>
    private volatile IReadOnlyList<string> mods = [];
    private Ledger ledger = new();
    /// <summary>The ledger is about another mod folder: a mod of that name in this one isn't the harness's.</summary>
    private bool elsewhere;

    public IReadOnlyList<string> Mods => mods;
    public bool Has(string folder) => mods.Contains(folder);
    public bool Leftovers { get; private set; } = File.Exists(Path.Combine(configFolder, "test-harness.ledger.json"));

    private void Save()
    {
        Directory.CreateDirectory(configFolder);
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(ledger));
        File.Move(file + ".new", file, true);
        mods = elsewhere ? [] : ledger.Mods.ToList();
    }

    /// <summary>Before the first change of a session.</summary>
    public void Begin(bool shown)
    {
        if (ledger.ShowPictures != null) return;
        ledger.ShowPictures = shown;
        Save();
    }

    private string Target(string folder)
    {
        if (!penumbra.Usable || penumbra.ModRoot() is not { Length: > 0 } root) throw new Refused(503, "no-penumbra", "Penumbra isn't running");
        if (!IsQaName(folder) || !PackPaths.IsFolderIn(root, folder)) throw new Refused(400, "bad-name", "a QA name is 'Hebe QA ' and up to 60 letters, digits, spaces, '_' or '-'");
        return Path.Combine(root, folder);
    }

    public void Create(string folder, QaPack pack)
    {
        string target = Target(folder);
        if (Directory.Exists(target) || File.Exists(target) || penumbra.Mods().Keys.Contains(folder, StringComparer.OrdinalIgnoreCase)) throw new Refused(409, "exists", "there is such a folder already");
        string root = Path.GetDirectoryName(target)!;
        if (ledger.Mods.Count > 0 && ledger.Root != root) throw new Refused(409, "other-folder", $"QA mods are left in {ledger.Root}; set Penumbra back to that folder and put back");
        ledger.Root = root;
        ledger.Mods.Add(folder);
        Save();
        pack.WriteTo(target);
        penumbra.Add(folder);
        if (!penumbra.Mods().ContainsKey(folder)) throw new Refused(502, "not-listed", "Penumbra didn't take the mod");
    }

    /// <summary>Removes the QA mods and every trace of them. What couldn't be removed is named and stays in the ledger.</summary>
    public (List<string> Removed, List<(string Folder, string Why)> Left) PutBack(SettingsStore store, IReadOnlyList<string> sites)
    {
        if (!File.Exists(file)) return ([], []);
        if (Leftovers) Load();
        List<string> removed = [];
        List<(string, string)> left = [];
        elsewhere = false;
        foreach (var folder in ledger.Mods.ToList())
        {
            try
            {
                string target = Target(folder);
                if (ledger.Root != Path.GetDirectoryName(target)) { left.Add((folder, "in another mod folder: " + ledger.Root)); elsewhere = true; continue; }
                if (penumbra.Mods().ContainsKey(folder))
                {
                    // Penumbra keeps a deleted mod's settings
                    foreach (var c in penumbra.Collections()) if (penumbra.OwnSettings(c, folder) != null) penumbra.Inherit(c, folder);
                    delete(folder);
                }
                else if (Directory.Exists(target) && !Workspace.IsLink(target)) Directory.Delete(target, true);
                if (penumbra.Mods().ContainsKey(folder) || Directory.Exists(target)) { left.Add((folder, "still there")); continue; }
                removed.Add(folder);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { left.Add((folder, e.Message)); }
        }
        foreach (var site in sites)
            try { if (Path.Combine(configFolder, "pictures", site) is var cached && Directory.Exists(cached)) Directory.Delete(cached, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left.Add((site + "'s pictures", e.Message)); }

        // straight into the store: after an unload the updater's queue is never read again
        foreach (var folder in removed) store.Current.Mods.Remove(folder);
        foreach (var site in sites) store.Current.SourceModes.Remove(site);
        if (ledger.ShowPictures is { } shown) store.Current.HidePictures = !shown;
        // without the save the names stay, so that the records go next time
        if (store.SaveNow())
        {
            ledger.Mods.RemoveAll(removed.Contains);
            ledger.ShowPictures = null;
        }
        else left.Add(("hebe.json", "couldn't be saved"));
        if (left.Count == 0) { ledger = new(); mods = []; File.Delete(file); } else Save();
        Leftovers = false;
        return (removed, left);
    }

    private void Load()
    {
        try { ledger = JsonSerializer.Deserialize<Ledger>(File.ReadAllText(file)) ?? new(); }
        catch (JsonException) { ledger = new(); }
        ledger.Mods = (ledger.Mods ?? []).Where(m => m != null && IsQaName(m)).ToList();
    }
}

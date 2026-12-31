using System.Text.Json;
using System.Text.Json.Nodes;
using Hebe.Penumbra;
using Hebe.Updates;

namespace Hebe.Tests.Support;

/// <summary>
/// Penumbra's mod list and settings as its source (1.7.2.1) has them, traps included: settings are a list of numbers by
/// group position; Reload throws when a pack has fewer groups than a collection's list; Reload and Add return normally
/// when a mod can't be loaded; dropping a mod stores its settings by group name, still with option positions.
/// </summary>
internal sealed class PenumbraSim(string root) : IPenumbra
{
    internal sealed class Own { public bool Enabled; public int Priority; public List<ulong> Bits = []; }
    internal sealed record Stored(bool Enabled, int Priority, Dictionary<string, ulong> Bits);
    internal sealed class Collection
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public readonly Dictionary<string, Own> Own = new(StringComparer.Ordinal);
        public readonly Dictionary<string, Stored> Stored = new(StringComparer.Ordinal);
        /// <summary>The mods in effect: what the character shows.</summary>
        public readonly HashSet<string> Cache = new(StringComparer.Ordinal);
    }
    private sealed class Mod { public string Name = ""; public List<ModGroup> Groups = []; public string Place = ""; }

    private readonly Dictionary<string, Mod> mods = new(StringComparer.Ordinal);
    private FileStream? held;

    public string Root { get; set; } = root;
    public bool Usable { get; set; } = true;
    public Collection A { get; private init; } = new();
    public Collection B { get; private init; } = new();
    public string ImportFolder { get; set; } = "";
    public string Selected { get; private set; } = "";
    public HashSet<string> Temporary { get; } = [];
    public HashSet<string> Unsupported { get; } = [];
    public List<string> Events { get; } = [];
    public List<string> Writes { get; } = [];
    public event Action<string>? Added;
    public event Action<string>? Deleted;
    /// <summary>Calls that throw instead of working.</summary>
    public HashSet<string> Throws { get; } = [];
    /// <summary>A collection whose options can't be written.</summary>
    public Guid? FailFor { get; set; }
    /// <summary>Like Penumbra compressing in the background: a file in the mod stays open after Add.</summary>
    public bool HoldAfterAdd { get; set; }
    public IEnumerable<Collection> All => [A, B];

    public void LetGo() { held?.Dispose(); held = null; }

    /// <summary>What Penumbra does when it starts: reads every visible folder, and its settings by group name.</summary>
    public PenumbraSim Restart()
    {
        LetGo();
        var next = new PenumbraSim(Root) { ImportFolder = ImportFolder, A = new() { Id = A.Id }, B = new() { Id = B.Id } };
        foreach (var (mine, theirs) in new[] { (A, next.A), (B, next.B) })
        {
            foreach (var (f, s) in mine.Stored) theirs.Stored[f] = s;
            foreach (var (f, o) in mine.Own) if (mods.TryGetValue(f, out var m)) theirs.Stored[f] = Store(o, m);
        }
        foreach (var d in new DirectoryInfo(Root).EnumerateDirectories().Where(d => !d.Attributes.HasFlag(FileAttributes.Hidden)))
        {
            next.Add(d.Name);
            if (next.mods.TryGetValue(d.Name, out var m) && mods.TryGetValue(d.Name, out var was)) m.Place = was.Place;
        }
        next.Events.Clear();
        return next;
    }

    public IReadOnlyDictionary<string, string> Mods() { Check("Mods"); return mods.ToDictionary(m => m.Key, m => m.Value.Name); }
    public string? ModRoot() { Check("ModRoot"); return Root; }
    public IReadOnlyList<Guid> Collections() { Check("Collections"); return [A.Id, B.Id]; }
    public bool Supports(IReadOnlyList<string> features) => !features.Any(Unsupported.Contains);
    public bool HasTemporarySettings(string folder) => Temporary.Contains(folder);

    public void Reload(string folder)
    {
        Check("Reload");
        if (!mods.TryGetValue(folder, out var mod)) return;
        if (!Directory.Exists(Path.Combine(Root, folder)))
        {
            foreach (var c in All)
            {
                if (c.Own.Remove(folder, out var own)) c.Stored[folder] = Store(own, mod);
                c.Cache.Remove(folder);
            }
            mods.Remove(folder);
            Temporary.Remove(folder);
            Raise(Deleted, "deleted", folder);
            return;
        }
        mod.Groups = [];
        if (Load(folder) is not { } loaded) return;
        (mod.Name, mod.Groups) = (loaded.Name, loaded.Groups);
        Temporary.Remove(folder);
        foreach (var c in All)
        {
            c.Cache.Remove(folder);
            if (!c.Own.TryGetValue(folder, out var own)) continue;
            if (own.Bits.Count > mod.Groups.Count) throw new ArgumentOutOfRangeException(nameof(folder), "Index was out of range.");
            while (own.Bits.Count < mod.Groups.Count) own.Bits.Add(DefaultOf(mod.Groups[own.Bits.Count]));
            Apply(c, folder);
        }
    }

    public void Add(string folder)
    {
        Check("Add");
        if (mods.ContainsKey(folder)) return;
        var loaded = Load(folder);
        if (HoldAfterAdd && Directory.Exists(Path.Combine(Root, folder)))
            held = new FileStream(Path.Combine(Root, folder, "meta.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (loaded == null) return;
        loaded.Place = Free((ImportFolder.Length > 0 ? ImportFolder + "/" : "") + Show(loaded.Name));
        mods[folder] = loaded;
        Selected = folder;
        foreach (var c in All)
        {
            if (!c.Stored.Remove(folder, out var s)) continue;
            c.Own[folder] = new Own { Enabled = s.Enabled, Priority = s.Priority, Bits = loaded.Groups.Select(g => s.Bits.TryGetValue(g.Name, out ulong b) ? Clamp(g, b) : DefaultOf(g)).ToList() };
            Apply(c, folder);
        }
        Raise(Added, "added", folder);
    }

    private readonly Dictionary<string, int> placesAsked = [];
    public int PlacesAsked(string folder) => placesAsked.GetValueOrDefault(folder);
    public string ListPlace(string folder) { Check("ListPlace"); placesAsked[folder] = PlacesAsked(folder) + 1; return mods[folder].Place; }

    public bool SetListPlace(string folder, string path)
    {
        Check("SetListPlace");
        Writes.Add($"place {folder} {path}");
        if (mods.Any(m => m.Key != folder && m.Value.Place == path)) return false;
        mods[folder].Place = path;
        return true;
    }

    public ModSettings? OwnSettings(Guid collection, string folder)
    {
        Check("OwnSettings");
        if (!Of(collection).Own.TryGetValue(folder, out var own)) return null;
        var groups = mods[folder].Groups;
        return new ModSettings(own.Enabled, own.Priority, groups.Select((g, i) => (g, i)).ToDictionary(x => x.g.Name, x => Names(x.g, own.Bits[x.i])));
    }

    public void Inherit(Guid collection, string folder) { Writes.Add("inherit " + folder); Of(collection).Own.Remove(folder); }

    public void SetEnabled(Guid collection, string folder, bool enabled)
    {
        Check("SetEnabled");
        Writes.Add($"enabled {folder} {enabled}");
        OwnOf(collection, folder).Enabled = enabled;
        Apply(Of(collection), folder);
    }

    public void SetPriority(Guid collection, string folder, int priority) { Writes.Add($"priority {folder} {priority}"); OwnOf(collection, folder).Priority = priority; }

    public void SetOptions(Guid collection, string folder, string group, IReadOnlyList<string> options)
    {
        Check("SetOptions");
        if (FailFor == collection) throw new InvalidOperationException("not now");
        Writes.Add($"options {folder} {group}={string.Join(",", options)}");
        int i = mods[folder].Groups.FindIndex(g => g.Name == group);
        var g = mods[folder].Groups[i];
        ulong bits = 0;
        foreach (var o in options)
        {
            int n = g.Options.ToList().IndexOf(o);
            if (n < 0) throw new InvalidOperationException("OptionMissing");
            bits = g.IsSingle ? (ulong)n : bits | 1UL << n;
        }
        OwnOf(collection, folder).Bits[i] = bits;
    }

    /// <summary>A player's settings, for a test to start from.</summary>
    public void Choose(Collection c, string folder, bool enabled, int priority, params (string Group, string[] Options)[] options)
    {
        SetEnabled(c.Id, folder, enabled);
        SetPriority(c.Id, folder, priority);
        foreach (var (g, o) in options) SetOptions(c.Id, folder, g, o);
        Writes.Clear();
    }

    public string Describe(Collection c, string folder) => OwnSettings(c.Id, folder) is { } s
        ? $"{(s.Enabled ? "on" : "off")} {s.Priority} " + string.Join("; ", s.Options.Select(o => $"{o.Key}={string.Join(",", o.Value)}")) : "none";

    private void Check(string call) { if (Throws.Contains(call)) throw new InvalidOperationException(call + " isn't ready"); }
    private Collection Of(Guid id) => All.First(c => c.Id == id);
    private Own OwnOf(Guid id, string folder)
    {
        var c = Of(id);
        if (!c.Own.TryGetValue(folder, out var own)) c.Own[folder] = own = new Own { Bits = mods[folder].Groups.Select(DefaultOf).ToList() };
        return own;
    }
    private static void Apply(Collection c, string folder) { if (c.Own[folder].Enabled) c.Cache.Add(folder); else c.Cache.Remove(folder); }
    private static Stored Store(Own o, Mod m) => new(o.Enabled, o.Priority, m.Groups.Select((g, i) => (g, i)).Where(x => x.i < o.Bits.Count).ToDictionary(x => x.g.Name, x => o.Bits[x.i]));
    private static ulong DefaultOf(ModGroup g) => g.IsSingle ? (ulong)Math.Max(0, g.Options.ToList().IndexOf(g.Defaults.FirstOrDefault() ?? "")) : g.Defaults.Aggregate(0UL, (b, d) => b | 1UL << g.Options.ToList().IndexOf(d));
    private static ulong Clamp(ModGroup g, ulong b) => g.IsSingle ? Math.Min(b, (ulong)Math.Max(0, g.Options.Count - 1)) : b & (g.Options.Count >= 64 ? ulong.MaxValue : (1UL << g.Options.Count) - 1);
    private static List<string> Names(ModGroup g, ulong b) => g.IsSingle ? g.Options.Skip((int)b).Take(1).ToList() : g.Options.Where((_, i) => (b >> i & 1) != 0).ToList();
    private static string Show(string name) => name.Trim().Replace('/', '\\');
    private string Free(string place)
    {
        string p = place;
        for (int i = 2; mods.Values.Any(m => m.Place == p); i++) p = $"{place} ({i})";
        return p;
    }
    private void Raise(Action<string>? e, string name, string folder) { Events.Add($"{name} {folder}"); e?.Invoke(folder); }

    private Mod? Load(string folder)
    {
        var file = Path.Combine(Root, folder, "meta.json");
        try
        {
            var json = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            if (json["Broken"] != null) return null;   // a pack Hebe finds fine and Penumbra doesn't
            if (json["FileVersion"]!.GetValue<int>() < 4) 
            {
                json["FileVersion"] = 4;
                var old = Directory.GetFiles(Path.Combine(Root, folder), "group_*.json").Order().ToList();
                if (old.Count > 0) json["Groups"] = new JsonArray(old.Select(g => JsonNode.Parse(File.ReadAllText(g))).ToArray());
                old.ForEach(File.Delete);
                File.WriteAllText(file, json.ToJsonString());
            }
            return new Mod { Name = json["Name"]!.GetValue<string>(), Groups = ModGroups.Read(json.ToJsonString()) };
        }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }
}

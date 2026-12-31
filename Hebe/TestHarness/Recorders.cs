using Hebe.Penumbra;
using Hebe.Updates;

namespace Hebe.TestHarness;

/// <summary>The last thousand entries, numbered, for clients that ask "what is new since".</summary>
internal sealed class Ring<T>
{
    private readonly Queue<(long Seq, T Item)> items = new();
    private long last;

    public void Add(T item) { lock (items) { items.Enqueue((++last, item)); if (items.Count > 1000) items.Dequeue(); } }
    public (long Next, List<(long Seq, T Item)> Items) Since(long seq) { lock (items) return (last, items.Where(i => i.Seq > seq).ToList()); }
}

internal sealed record Notice(string Kind, string Text, IReadOnlyList<string> Folders);

internal sealed class RecordedNotices(INotices real, Ring<Notice> ring) : INotices
{
    private void Add(string kind, string text, IReadOnlyList<(string Folder, string Name)> mods) => ring.Add(new Notice(kind, text, mods.Select(m => m.Folder).ToList()));

    public void Updated(IReadOnlyList<(string Folder, string Name)> mods) { Add("updated", NoticeText.Names(mods), mods); real.Updated(mods); }
    public void Moved(string site, IReadOnlyList<(string Folder, string Name)> mods) { Add("moved", NoticeText.MovedTitle(site, mods.Count), mods); real.Moved(site, mods); }
    public void Available(IReadOnlyList<(string Folder, string Name)> mods) { Add("available", NoticeText.Names(mods), mods); real.Available(mods); }
    public void Problem(string text, string? folder) { ring.Add(new Notice("problem", text, folder == null ? [] : [folder])); real.Problem(text, folder); }
}

/// <summary>The real Penumbra, except that adding a QA mod can be made to do nothing a few times.</summary>
internal sealed class FaultyPenumbra(IPenumbra real) : IPenumbra
{
    private readonly Dictionary<string, int> skipAdds = new(StringComparer.Ordinal);
    public void SkipAdds(string folder, int times) => skipAdds[folder] = times;
    public void Clear() => skipAdds.Clear();

    public void Add(string folder)
    {
        if (skipAdds.TryGetValue(folder, out int left) && left > 0) { skipAdds[folder] = left - 1; return; }
        real.Add(folder);
    }

    public bool Usable => real.Usable;
    public string? ModRoot() => real.ModRoot();
    public IReadOnlyDictionary<string, string> Mods() => real.Mods();
    public void Reload(string folder) => real.Reload(folder);
    public string ListPlace(string folder) => real.ListPlace(folder);
    public bool SetListPlace(string folder, string path) => real.SetListPlace(folder, path);
    public IReadOnlyList<Guid> Collections() => real.Collections();
    public ModSettings? OwnSettings(Guid collection, string folder) => real.OwnSettings(collection, folder);
    public void Inherit(Guid collection, string folder) => real.Inherit(collection, folder);
    public void SetEnabled(Guid collection, string folder, bool enabled) => real.SetEnabled(collection, folder, enabled);
    public void SetPriority(Guid collection, string folder, int priority) => real.SetPriority(collection, folder, priority);
    public void SetOptions(Guid collection, string folder, string group, IReadOnlyList<string> options) => real.SetOptions(collection, folder, group, options);
    public bool HasTemporarySettings(string folder) => real.HasTemporarySettings(folder);
    public bool Supports(IReadOnlyList<string> features) => real.Supports(features);
}

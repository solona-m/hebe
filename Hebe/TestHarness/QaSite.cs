using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hebe.Core;

namespace Hebe.TestHarness;

internal sealed record QaGroup(string Name, string Type, ulong Default, string[] Options);

/// <summary>What a QA mod or pack is made of.</summary>
internal sealed record QaPack(string Name, string Author, string Version, string Website, QaGroup[] Groups)
{
    private byte[] Meta() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        FileVersion = 4, Name, Author, Version, Website, RequiredFeatures = Array.Empty<string>(),
        Groups = Groups.Select(g => new { g.Name, g.Type, DefaultSettings = g.Default, Options = g.Options.Select(o => new { Name = o }) }),
    });

    private IEnumerable<(string Name, byte[] Data)> Files => [("meta.json", Meta()), ("version.txt", System.Text.Encoding.UTF8.GetBytes(Version))];

    public byte[] Zip()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, data) in Files) { using var s = zip.CreateEntry(name).Open(); s.Write(data); }
        return ms.ToArray();
    }

    public void WriteTo(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var (name, data) in Files) File.WriteAllBytes(Path.Combine(folder, name), data);
    }
}

/// <summary>A site that exists only in memory and knows only this session's QA mods.</summary>
internal sealed partial class QaSite(string id, Func<string, bool> isQaMod) : IUpdateSource
{
    private sealed record Entry(QaPack Pack, byte[] Zip, bool Picture, bool Auto);

    [GeneratedRegex(@"^[a-z0-9-]{1,100}\z")] private static partial Regex Slug();
    public static bool IsSlug(string slug) => Slug().IsMatch(slug);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Entry> published = new(StringComparer.Ordinal);
    /// <summary>What the last check found.</summary>
    private volatile IReadOnlyDictionary<string, Entry>? mods;
    public volatile bool Down, NewerSchema;

    public string Id => id;
    public string DisplayName => id;
    public bool HasList => mods != null;
    private string Root => $"https://{id}.invalid/";
    public string LinkOf(string slug) => $"{Root}mods/{slug}/";

    public string Publish(string slug, QaPack pack, bool picture, bool auto)
    {
        published[slug] = new Entry(pack with { Website = LinkOf(slug) }, (pack with { Website = LinkOf(slug) }).Zip(), picture, auto);
        return LinkOf(slug);
    }

    public void Clear() { published.Clear(); (Down, NewerSchema, mods) = (false, false, null); }

    public bool Recognises(string? website) => website?.StartsWith(Root, StringComparison.OrdinalIgnoreCase) == true;

    public Task Refresh(CancellationToken ct)
    {
        if (Down) throw new UpdateException(UpdateProblem.Network);
        mods = NewerSchema ? null : new Dictionary<string, Entry>(published);
        return NewerSchema ? throw new NewerSchemaException() : Task.CompletedTask;
    }

    public MatchResult Match(InstalledMod mod, string? confirmedKey)
    {
        if (mods is not { } listed || !isQaMod(mod.Folder)) return new MatchResult.None();
        bool linked = Recognises(mod.Website);
        string? slug = linked ? listed.Keys.FirstOrDefault(s => LinkOf(s) == mod.Website) : listed.Keys.FirstOrDefault(s => KeyOf(s) == confirmedKey);
        if (slug != null) return new MatchResult.Found(OfferOf(slug, listed[slug]));
        var named = linked ? [] : listed.Where(m => m.Value.Pack.Name == mod.Name).Select(m => OfferOf(m.Key, m.Value)).ToList();
        return named.Count > 0 ? new MatchResult.Suggest(named) : new MatchResult.None();
    }

    private string KeyOf(string slug) => $"{id}/{slug}";

    private Offer OfferOf(string slug, Entry entry)
    {
        var (pack, zip, picture, auto) = entry;
        string sha = Sha(zip);
        return new Offer(id, KeyOf(slug), slug, pack.Name, pack.Author, pack.Version, zip.Length, sha, auto, LinkOf(slug))
            { Picture = picture ? Picture.Of(id, slug, sha[..8], $"{Root}img/{slug}.jpg", QaPicture.Width, QaPicture.Height) : null };
    }

    public Task Download(Offer offer, string file, IProgress<double>? progress, CancellationToken ct)
    {
        if (Down) throw new UpdateException(UpdateProblem.Network);
        byte[] zip = published[offer.DownloadSlug].Zip;
        return Sha(zip) == offer.Sha256 ? File.WriteAllBytesAsync(file, zip, ct) : throw new UpdateException(UpdateProblem.Mismatch);
    }

    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public Task<byte[]> FetchPicture(Picture picture, CancellationToken ct) => Task.FromResult(QaPicture.Jpeg);
    public void Dispose() { }
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hebe.Core;

namespace Hebe.Sources;

/// <summary>
/// solona.art's updates.json, schema 1. The contract is docs/updates-feed.md in the site's repository. An entry that
/// breaks a rule is skipped alone; a feed broken as a whole throws InvalidDataException.
/// </summary>
public sealed partial class SolonaFeed
{
    public const string Site = "solona.art";
    public const int MaxBytes = 4 * 1024 * 1024;

    private sealed record Entry(string Slug, string Name, string PackName, string Author, string Version, long Size, string Sha256, bool Auto, Picture? Picture = null, bool AskBeforeMove = false);

    private readonly string download;
    private readonly Dictionary<string, Entry> mods = new(StringComparer.Ordinal);
    /// <summary>The same entries by the name in the pack: every installed mod is matched again for each change on screen, so this can't be a search.</summary>
    private ILookup<string, Entry> byPackName = Array.Empty<Entry>().ToLookup(e => e.PackName);
    /// <summary>By the bare name, on the site or in the pack, for copies from Heliosphere.</summary>
    private ILookup<string, Entry> byPlainName = Array.Empty<Entry>().ToLookup(e => e.Name);
    private readonly Dictionary<string, Entry> hidden = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> renames = new(StringComparer.Ordinal);

    [GeneratedRegex(@"^[a-z0-9-]{1,100}\z")] private static partial Regex Slug();
    [GeneratedRegex(@"^[0-9a-f]{64}\z")] private static partial Regex Hash();
    [GeneratedRegex(@"^img/([a-z0-9-]{1,100})/[0-9]{1,2}-[0-9]{1,4}\.jpg\?v=([0-9a-f]{8})\z")] private static partial Regex PictureAddress();
    [GeneratedRegex(@"^https?://(www\.)?solona\.art/mods/([a-z0-9-]{1,100})/?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Website();

    private SolonaFeed(string download) => this.download = download;

    public IEnumerable<string> Slugs => mods.Keys;

    public static SolonaFeed Parse(byte[] utf8)
    {
        try
        {
            using var doc = JsonDocument.Parse(utf8);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var schema) || !schema.TryGetInt64(out long number))
                throw new InvalidDataException("no schema");
            if (number != 1) throw new NewerSchemaException();
            var feed = new SolonaFeed(Text(root, "download", 500) ?? "");
            if (feed.download.Split("{slug}").Length != 2 || !HttpFetcher.IsSafe(feed.Address("x"), SolonaArtSource.Hosts)) throw new InvalidDataException("bad download address");
            foreach (var e in root.GetProperty("mods").EnumerateArray())
                if (Text(e, "slug", 100) is { } slug && Slug().IsMatch(slug) && Read(e, slug) is { } entry) feed.mods.TryAdd(slug, entry);
            foreach (var e in root.GetProperty("hidden").EnumerateArray())
                if (ReadHidden(e) is { } entry)
                    foreach (var id in e.GetProperty("ids").EnumerateArray())
                        if (id.ValueKind == JsonValueKind.String && id.GetString() is { } text && Hash().IsMatch(text)) feed.hidden.TryAdd(text, entry with { Slug = text });
            foreach (var r in root.GetProperty("renames").EnumerateObject())
                if (Slug().IsMatch(r.Name) && r.Value.ValueKind == JsonValueKind.String && r.Value.GetString() is { } to && feed.mods.ContainsKey(to)) feed.renames.TryAdd(r.Name, to);
            feed.byPackName = feed.mods.Values.ToLookup(e => e.PackName, StringComparer.Ordinal);
            feed.byPlainName = feed.mods.Values.SelectMany(e => new[] { Plain(e.Name), Plain(e.PackName) }.Where(n => n.Length > 0).Distinct().Select(n => (Name: n, Entry: e)))
                                   .ToLookup(x => x.Name, x => x.Entry, StringComparer.Ordinal);
            return feed;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new InvalidDataException("the feed can't be read", e);
        }
    }

    public Uri Address(string slug) => Uri.TryCreate(download.Replace("{slug}", slug), UriKind.Absolute, out var uri) ? uri : throw new InvalidDataException("bad download address");

    public MatchResult Match(InstalledMod mod, string? confirmedKey)
    {
        if (SlugOf(mod.Website) is { } slug)
        {
            if (mods.TryGetValue(slug, out var e) || (renames.TryGetValue(slug, out var now) && mods.TryGetValue(now, out e))) return new MatchResult.Found(Make(e, slug));
            if (hidden.TryGetValue(HiddenId(slug), out var h))
                return new MatchResult.Found(new Offer(Site, h.Slug, slug, FeedText.Clean(mod.Name), "", h.Version, h.Size, h.Sha256, h.Auto, null));
            return new MatchResult.None();
        }
        if (confirmedKey != null && mods.TryGetValue(confirmedKey, out var confirmed)) return new MatchResult.Found(Make(confirmed, confirmed.Slug));
        string name = FeedText.Clean(mod.Name), author = FeedText.Clean(mod.Author);
        if (name.Length == 0) return new MatchResult.None();
        var fits = byPackName[name].Where(e => author.Length == 0 || e.Author == author).Select(e => Make(e, e.Slug)).ToList();
        return fits.Count > 0 ? new MatchResult.Suggest(fits) : new MatchResult.None();
    }

    /// <summary>For one of Solona's mods from Heliosphere: only when one mod alone has that name.</summary>
    public Offer? MatchCopy(InstalledMod mod) => mod.Heliosphere is { } copy && byPlainName[Plain(FeedText.Clean(copy.Name))].ToList() is [{ Auto: true } own]
                                                 && own.Author == FeedText.Clean(mod.Author) ? Make(own, own.Slug) : null;

    private static string Plain(string name) => name.EndsWith(" - by Solona", StringComparison.Ordinal) ? name[..^12].TrimEnd() : name;

    public static string? SlugOf(string? website) => Website().Match(website ?? "") is { Success: true } m ? m.Groups[2].Value.ToLowerInvariant() : null;

    private static string HiddenId(string slug) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"https://solona.art/mods/{slug}/")));

    private static Offer Make(Entry e, string downloadSlug) =>
        new(Site, e.Slug, downloadSlug, e.Name, e.Author, e.Version, e.Size, e.Sha256, e.Auto, $"https://solona.art/mods/{e.Slug}/") { Picture = e.Picture, AskBeforeMove = e.AskBeforeMove };

    private static Entry? Read(JsonElement e, string slug) =>
        Text(e, "name", 200) is { Length: > 0 } name && Text(e, "packName", 200) is { } pack && Text(e, "author", 200) is { } author && ReadHidden(e) is { } rest
            ? rest with { Slug = slug, Name = name, PackName = pack, Author = author, Picture = ReadPicture(e, slug),
                          // anything but a plain false asks: a stop switch that is misread must stop
                          AskBeforeMove = e.TryGetProperty("askBeforeMove", out var ask) && ask.ValueKind != JsonValueKind.False } : null;

    /// <summary>A bad picture costs the picture only. The feed also says whether it is NSFW; Hebe shows it either way, because the player has the mod.</summary>
    private static Picture? ReadPicture(JsonElement e, string slug) =>
        e.TryGetProperty("picture", out var p) && Text(p, "src", 200) is { } src && Number(p, "width") is { } width && Number(p, "height") is { } height
            && PictureAddress().Match(src) is { Success: true } m && m.Groups[1].Value == slug ? Picture.Of(Site, slug, m.Groups[2].Value, "https://solona.art/" + src, width, height) : null;

    private static int? Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : null;

    private static Entry? ReadHidden(JsonElement e) =>
        Text(e, "version", 32) is { } version && e.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out long bytes) && bytes > 0
        && Text(e, "sha256", 64) is { } sha && Hash().IsMatch(sha) && e.TryGetProperty("auto", out var auto) && auto.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? new Entry("", "", "", "", version, bytes, sha, auto.GetBoolean()) : null;

    private static string? Text(JsonElement e, string name, int cap)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return null;
        string s;
        try { s = v.GetString()!; }
        catch (InvalidOperationException) { return null; }   // half an emoji in the JSON
        return FeedText.Length(s) <= cap && FeedText.Clean(s) == s ? s : null;
    }
}

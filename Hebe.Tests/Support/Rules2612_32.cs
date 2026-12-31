// The rule of Hebe 2612.32, frozen: which installed mods are whose, what is remembered, what starts by itself, what a button starts,
// and what a page shows. Copied from that release by a script, with only the namespace changed and the updater's fields passed in, so
// that a new rule can be compared with it. Don't edit it. It goes when the rule is next changed on purpose (docs/adr/0005).
#nullable enable
using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Hebe.Tests.Before;

// ---- Configuration.cs

/// <summary>What Hebe remembers about one mod.</summary>
public sealed class ModRecord
{
    /// <summary>The player's choice for this mod; null follows the setting for its source.</summary>
    public UpdateMode? Choice { get; set; }
    /// <summary>The feed's hash when the mod was first seen or last installed.</summary>
    public string? BaselineSha { get; set; }
    /// <summary>Which of the source's mods that hash is for.</summary>
    public string? BaselineKey { get; set; }
    /// <summary>The pack Hebe installed last.</summary>
    public string? InstalledSha { get; set; }
    /// <summary>The player said this copy may be updated although it names another author.</summary>
    public bool AuthorAccepted { get; set; }
    /// <summary>The entry the player picked for a copy without a website.</summary>
    public string? ConfirmedKey { get; set; }
    /// <summary>The player said this copy isn't from the source.</summary>
    public bool Refused { get; set; }
    /// <summary>The pack that failed last, and when: it is tried once a day.</summary>
    public string? TriedSha { get; set; }
    public DateTime? TriedAt { get; set; }
    /// <summary>Since when an update has waited for another plugin's temporary settings.</summary>
    public DateTime? WaitingSince { get; set; }
}

/// <summary>What Hebe remembers about one of Solona's mods on Heliosphere, by Heliosphere's ID: its folder names change with every version.</summary>
public sealed class HeliosphereRecord
{
    /// <summary>Hebe took it over once. If Heliosphere puts its copy back, only the player's click moves it again.</summary>
    public bool Moved { get; set; }
    /// <summary>The player's choice for the copy.</summary>
    public UpdateMode? Choice { get; set; }
    /// <summary>Moves that didn't go through, by the hash of the copy's marker: two folders can hold the same mod in different versions.</summary>
    public Dictionary<string, HeldMove> Held { get; set; } = [];
}

/// <summary>The pack isn't downloaded again by itself while the site and the copy stay as they are.</summary>
public sealed class HeldMove
{
    public string? Pack { get; set; }
    /// <summary>By exact name. Empty when the pack itself didn't work.</summary>
    public List<LostChoice> Missing { get; set; } = [];
}

public sealed class Configuration
{
    public int Version { get; set; } = 1;
    /// <summary>Only what the player chose; a source's own default is never written down.</summary>
    public Dictionary<string, UpdateMode> SourceModes { get; set; } = [];
    /// <summary>By Penumbra's folder name.</summary>
    public Dictionary<string, ModRecord> Mods { get; set; } = [];

    /// <summary>By Heliosphere's ID of the mod.</summary>
    public Dictionary<string, HeliosphereRecord> Heliosphere { get; set; } = [];

    /// <summary>Said this way round because a value left at its default isn't written.</summary>
    public bool HidePictures { get; set; }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, Converters = { new JsonStringEnumConverter() } };

    /// <summary>
    /// A missing file is a fresh install, so the sources' defaults apply. One that can't be read is kept as .bad and the
    /// sources only notify: the player may have turned automatic updates off in it. Pictures stay hidden for the same reason.
    /// </summary>
    public static Configuration Load(string file, IEnumerable<string> sources, Action<string> log)
    {
        if (!File.Exists(file)) return new Configuration();
        try
        {
            var c = JsonSerializer.Deserialize<Configuration>(File.ReadAllBytes(file), Options) ?? throw new JsonException("empty");
            c.SourceModes ??= [];
            c.Mods ??= [];
            foreach (var k in c.Mods.Where(m => m.Value == null).Select(m => m.Key).ToList()) c.Mods.Remove(k);
            c.Heliosphere = (c.Heliosphere ?? []).Where(h => h.Value != null).ToDictionary(h => h.Key, h => h.Value);
            foreach (var h in c.Heliosphere.Values)
            {
                h.Held = (h.Held ?? []).Where(m => m.Value != null).ToDictionary(m => m.Key, m => m.Value);
                foreach (var m in h.Held.Values) m.Missing = (m.Missing ?? []).Where(l => l?.Group != null).ToList();
            }
            return c;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            log($"Hebe's settings can't be read, so updates only notify until you choose again. {e.Message}");
            try { File.Copy(file, file + ".bad", true); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return new Configuration { SourceModes = sources.ToDictionary(s => s, _ => UpdateMode.NotifyOnly), HidePictures = true };
        }
    }

    public bool Save(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using (var fs = new FileStream(file + ".new", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, this, Options);
                fs.Flush(true);
            }
            File.Move(file + ".new", file, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

// ---- IUpdateSource.cs

public enum UpdateMode
{
    Automatic,
    NotifyOnly,
    /// <summary>For one mod only, never for a whole source.</summary>
    Never,
}

/// <summary>The current pack of one mod. <see cref="Key"/> names it in the config; for a hidden mod it is the ID, never its address.</summary>
public sealed record Offer(string Key, string DownloadSlug, string DisplayName, string Author, string Version, long Size, string Sha256, bool Auto, string? Page)
{
    /// <summary>Its picture on the site; a hidden mod never has one.</summary>
    public Picture? Picture { get; init; }
    /// <summary>A copy of it from Heliosphere moves only when the player asks: the site's stop switch.</summary>
    public bool AskBeforeMove { get; init; }
}

public abstract record MatchResult
{
    public sealed record Found(Offer Offer) : MatchResult;
    public sealed record Suggest(IReadOnlyList<Offer> Offers) : MatchResult;
    public sealed record None : MatchResult;
}

// ---- Sources/Picture.cs

/// <summary>A mod's picture on solona.art. A changed picture has a new address. The feed also says whether it is NSFW; Hebe shows it either way, because the player has the mod.</summary>
public sealed partial record Picture
{
    public const int MaxBytes = 256 * 1024, MaxSide = 1024;

    [GeneratedRegex(@"^img/([a-z0-9-]{1,100})/[0-9]{1,2}-[0-9]{1,4}\.jpg\?v=([0-9a-f]{8})\z")] private static partial Regex Address();

    public string Src { get; }
    public string Slug { get; }
    public int Width { get; }
    public int Height { get; }
    private readonly string version;

    private Picture(string src, string slug, string version, int width, int height) =>
        (Src, Slug, this.version, Width, Height) = (src, slug, version, width, height);

    /// <summary>Null unless it is this mod's own picture and everything about it is as the feed's contract says.</summary>
    public static Picture? Of(string slug, string src, int width, int height) =>
        Address().Match(src) is { Success: true } m && m.Groups[1].Value == slug && Fits(width, height)
            ? new Picture(src, slug, m.Groups[2].Value, width, height) : null;

    public static bool Fits(int width, int height) => width is > 0 and <= MaxSide && height is > 0 and <= MaxSide;

    public Uri Uri => new("https://solona.art/" + Src);
    /// <summary>Made of checked characters only.</summary>
    public string FileName => $"{Slug}.{version}.jpg";
}

// ---- Sources/FeedText.cs

/// <summary>
/// Cleans a name the way the feed's were: control, format and line-separator characters and lone surrogates out, then
/// the spaces at either end. By Rune, never by char, so an emoji's two halves stay together. Lengths are in code points.
/// </summary>
public static class FeedText
{
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (!text.AsSpan().ContainsAnyExceptInRange(' ', '~')) return text.Trim();   // plain ASCII, as nearly all names are
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length;)
        {
            if (!Rune.TryGetRuneAt(text, i, out var rune)) { i++; continue; }
            if (!IsHidden(rune)) sb.Append(rune.ToString());
            i += rune.Utf16SequenceLength;
        }
        return sb.ToString().Trim();
    }

    public static bool IsHidden(Rune r) => Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format
        or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate;

    public static int Length(string text) => text.EnumerateRunes().Count();
}

// ---- Sources/SolonaFeed.cs

/// <summary>The feed is of a later schema: change nothing, and say Hebe needs an update.</summary>
public sealed class NewerSchemaException : Exception;

/// <summary>
/// solona.art's updates.json, schema 1. The contract is docs/updates-feed.md in the site's repository. An entry that
/// breaks a rule is skipped alone; a feed broken as a whole throws InvalidDataException.
/// </summary>
public sealed partial class SolonaFeed
{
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
            if (feed.download.Split("{slug}").Length != 2 || !HttpFetcher.IsSafe(feed.Address("x"))) throw new InvalidDataException("bad download address");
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
        // certainly Solona's, so nothing is asked, but only when one mod alone has that name
        if (mod.Heliosphere is { } copy)
            return byPlainName[Plain(FeedText.Clean(copy.Name))].ToList() is [{ Auto: true } own] && own.Author == FeedText.Clean(mod.Author)
                ? new MatchResult.Found(Make(own, own.Slug)) : new MatchResult.None();
        if (SlugOf(mod.Website) is { } slug)
        {
            if (mods.TryGetValue(slug, out var e) || (renames.TryGetValue(slug, out var now) && mods.TryGetValue(now, out e))) return new MatchResult.Found(Make(e, slug));
            if (hidden.TryGetValue(HiddenId(slug), out var h))
                return new MatchResult.Found(new Offer(h.Slug, slug, FeedText.Clean(mod.Name), "", h.Version, h.Size, h.Sha256, h.Auto, null));
            return new MatchResult.None();
        }
        if (confirmedKey != null && mods.TryGetValue(confirmedKey, out var confirmed)) return new MatchResult.Found(Make(confirmed, confirmed.Slug));
        string name = FeedText.Clean(mod.Name), author = FeedText.Clean(mod.Author);
        if (name.Length == 0) return new MatchResult.None();
        var fits = byPackName[name].Where(e => author.Length == 0 || e.Author == author).Select(e => Make(e, e.Slug)).ToList();
        return fits.Count > 0 ? new MatchResult.Suggest(fits) : new MatchResult.None();
    }

    private static string Plain(string name) => name.EndsWith(" - by Solona", StringComparison.Ordinal) ? name[..^12].TrimEnd() : name;

    public static string? SlugOf(string? website) => Website().Match(website ?? "") is { Success: true } m ? m.Groups[2].Value.ToLowerInvariant() : null;

    private static string HiddenId(string slug) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"https://solona.art/mods/{slug}/")));

    private static Offer Make(Entry e, string downloadSlug) =>
        new(e.Slug, downloadSlug, e.Name, e.Author, e.Version, e.Size, e.Sha256, e.Auto, $"https://solona.art/mods/{e.Slug}/") { Picture = e.Picture, AskBeforeMove = e.AskBeforeMove };

    private static Entry? Read(JsonElement e, string slug) =>
        Text(e, "name", 200) is { Length: > 0 } name && Text(e, "packName", 200) is { } pack && Text(e, "author", 200) is { } author && ReadHidden(e) is { } rest
            ? rest with { Slug = slug, Name = name, PackName = pack, Author = author, Picture = ReadPicture(e, slug),
                          // anything but a plain false asks: a stop switch that is misread must stop
                          AskBeforeMove = e.TryGetProperty("askBeforeMove", out var ask) && ask.ValueKind != JsonValueKind.False } : null;

    /// <summary>A bad picture costs the picture only.</summary>
    private static Picture? ReadPicture(JsonElement e, string slug) =>
        e.TryGetProperty("picture", out var p) && Text(p, "src", 200) is { } src && Number(p, "width") is { } width && Number(p, "height") is { } height
            ? Picture.Of(slug, src, width, height) : null;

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

// ---- Updates/InstalledMod.cs

/// <summary>What Hebe knows about a mod in Penumbra, from its meta.json. <see cref="Folder"/> is Penumbra's exact folder name.</summary>
public sealed record InstalledMod(string Folder, string Name, string Author, string Version, string Website)
{
    /// <summary>Set for a mod of Solona's that Heliosphere installed and still keeps.</summary>
    public HeliosphereCopy? Heliosphere { get; init; }
}

// ---- Updates/InstalledMods.cs

/// <summary>Reads the mods' meta.json files, off the game thread, and again only when a file changed. Of Heliosphere's mods only Solona's own get in, as copies.</summary>
public sealed class InstalledMods
{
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
            if (OtherManagers.HasMarker(path) && (copy = OtherManagers.SolonasCopy(path)) == null) continue;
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

            void Keep(InstalledMod mod) { if (copy != null || !OtherManagers.HasPrefix(path) || SolonaFeed.SlugOf(mod.Website) != null) found[folder] = mod with { Heliosphere = copy }; }
        }
        return found;
    }
}

// ---- Updates/OtherManagers.cs

/// <summary>One of Solona's own mods as Heliosphere installed it. <see cref="MarkerSha"/> is the hash of its marker file, to notice when Heliosphere changes it.</summary>
public sealed record HeliosphereCopy(string Id, string Name, string Version, string MarkerSha);

/// <summary>
/// Mods that Heliosphere keeps are Heliosphere's: Hebe never updates, suggests or draws on them. Its marker file counts
/// by itself, readable or not, since many of its folders lack the "hs-" prefix. A folder that can't be read counts too.
/// The one exception is a copy that is certainly Solona's own (<see cref="SolonasCopy"/>, docs/adr/0004).
/// </summary>
public static partial class OtherManagers
{
    public const string HeliosphereFile = "heliosphere.json";
    /// <summary>Solona's account on Heliosphere, as every marker file of these mods has it.</summary>
    public const string SolonasAuthorId = "917b88b2-a25f-40e0-9abf-fcf2650abb1d";
    private const int MaxMarkerBytes = 64 * 1024;

    [GeneratedRegex(@"^https?://(www\.)?heliosphere\.app(/|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Website();

    /// <param name="website">The mod's own Website: a folder Hebe moved keeps its "hs-" name, but leads to solona.art.</param>
    public static bool IsManaged(string folder, string? website = null) => HasMarker(folder) || (HasPrefix(folder) && SolonaFeed.SlugOf(website) == null);

    public static bool HasPrefix(string folder) => Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)).StartsWith("hs-", StringComparison.OrdinalIgnoreCase);

    public static bool HasMarker(string folder)
    {
        try { return Directory.EnumerateFileSystemEntries(folder).Any(f => string.Equals(Path.GetFileName(f), HeliosphereFile, StringComparison.OrdinalIgnoreCase)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>
    /// Null unless the marker, the mod's meta.json and its Website all say this is a mod of Solona's from Heliosphere. The
    /// marker alone isn't enough: another author's mod can lie in a folder that still has one.
    /// </summary>
    public static HeliosphereCopy? SolonasCopy(string folder)
    {
        if (ReadMarker(folder) is not { } bytes || PackMeta.OfFolder(folder) is not { } meta || !Website().IsMatch(meta.Website)) return null;
        try
        {
            using var doc = JsonDocument.Parse(bytes.AsMemory().StartsWithBom() ? bytes.AsMemory(3) : bytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            string Text(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            string id = Text("Id"), name = Text("Name"), version = Text("Version");
            if (!string.Equals(Text("AuthorId"), SolonasAuthorId, StringComparison.OrdinalIgnoreCase) || Text("Variant") != "Default") return null;
            if (id.Trim().Length == 0 || version.Trim().Length == 0 || FeedText.Clean(name).Length == 0 || PlainName(meta.Name) != FeedText.Clean(name)) return null;
            return new HeliosphereCopy(id, name, version, Hash(bytes));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }   // the latter: half an emoji
    }

    /// <summary>Null when there is none, or it can't be read now.</summary>
    public static string? MarkerSha(string folder) => ReadMarker(folder) is { } bytes ? Hash(bytes) : null;

    /// <summary>Heliosphere names a mod "[HS] Name (Variant)"; the variant is missing when there is only one.</summary>
    private static string PlainName(string name)
    {
        name = FeedText.Clean(name);
        if (name.StartsWith("[HS] ", StringComparison.Ordinal)) name = name[5..];
        if (name.EndsWith(" (Default)", StringComparison.Ordinal)) name = name[..^10];
        return name.Trim();
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static byte[]? ReadMarker(string folder)
    {
        try
        {
            using var file = new FileStream(Path.Combine(folder, HeliosphereFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > MaxMarkerBytes) return null;
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

// ---- Updates/PackMeta.cs

/// <summary>The fields of a mod's meta.json that Hebe reads.</summary>
public sealed record PackMeta(string Name, string Author, string Version, string Website, long FileVersion, IReadOnlyList<string> RequiredFeatures)
{
    /// <summary>Throws JsonException when the text isn't a JSON object.</summary>
    public static PackMeta Read(byte[] utf8)
    {
        using var doc = JsonDocument.Parse(utf8.AsMemory().StartsWithBom() ? utf8.AsMemory(3) : utf8, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("not an object");
        string Text(string name)
        {
            try { return root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : ""; }
            catch (InvalidOperationException) { return ""; }
        }
        long version = root.TryGetProperty("FileVersion", out var fv) && fv.ValueKind == JsonValueKind.Number && fv.TryGetInt64(out long n) ? n : 0;
        var features = root.TryGetProperty("RequiredFeatures", out var rf) && rf.ValueKind == JsonValueKind.Array
            ? rf.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.String).Select(f => f.GetString()!).ToList() : [];
        return new PackMeta(Text("Name"), Text("Author"), Text("Version"), Text("Website"), version, features);
    }

    /// <summary>Reads a file that Penumbra may be writing or compressing.</summary>
    public static string ReadShared(string file)
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }

    /// <summary>Null when the folder has no readable meta.json.</summary>
    public static PackMeta? OfFolder(string folder)
    {
        try { return Read(System.Text.Encoding.UTF8.GetBytes(ReadShared(Path.Combine(folder, "meta.json")))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}

internal static class Bom
{
    public static bool StartsWithBom(this Memory<byte> data) => data.Span.StartsWith(Encoding.UTF8.Preamble);
}

// ---- Updates/UpdateRules.cs

/// <summary>When a mod is updated: the feed contract's rules 3 and 7.</summary>
public static class UpdateRules
{
    /// <param name="baselineSha">The feed's hash when the mod was first seen or last installed; null on first sight.</param>
    /// <param name="installedSha">The pack Hebe itself installed last. Its own version text may be lower than the feed's, so the hash decides.</param>
    public static bool IsNewer(string installedVersion, Offer offer, string? baselineSha, string? installedSha)
    {
        if (installedSha == offer.Sha256) return false;
        bool changed = baselineSha != null && baselineSha != offer.Sha256;
        return VersionText.Compare(offer.Version, installedVersion) switch
        {
            > 0 => true,
            < 0 => false,
            _ => changed,   // the same, or one side can't be read
        };
    }

    /// <summary>
    /// Whether a copy from Heliosphere may be replaced: never by something older. Both versions it states count, since
    /// the marker's and meta.json's can differ. A version that can't be read is no permission.
    /// </summary>
    public static bool CanMove(InstalledMod mod, Offer offer) =>
        mod.Heliosphere is { } copy && VersionText.Compare(offer.Version, copy.Version) >= 0 && VersionText.Compare(offer.Version, mod.Version) >= 0;

    /// <summary>The copy names someone else: it may be another person's version of the mod. A hidden entry has no author to compare.</summary>
    public static bool AsksAuthor(string installedAuthor, Offer offer)
    {
        var mine = FeedText.Clean(installedAuthor);
        return mine.Length > 0 && offer.Author.Length > 0 && !string.Equals(mine, offer.Author, StringComparison.OrdinalIgnoreCase);
    }

    public static UpdateMode Effective(UpdateMode? mod, UpdateMode? source, UpdateMode sourceDefault) => mod ?? source ?? sourceDefault;
}

// ---- Updates/VersionText.cs

/// <summary>Versions as the feed's rule 6 wants them: dotted whole numbers, a missing part is 0, so 1.1 equals 1.1.0 (System.Version disagrees).</summary>
public static class VersionText
{
    /// <summary>-1, 0 or 1; null when either side isn't dotted whole numbers.</summary>
    public static int? Compare(string? a, string? b)
    {
        if (Parse(a) is not { } x || Parse(b) is not { } y) return null;
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int c = (i < x.Length ? x[i] : 0).CompareTo(i < y.Length ? y[i] : 0);
            if (c != 0) return Math.Sign(c);
        }
        return 0;
    }

    private static BigInteger[]? Parse(string? s)
    {
        s = s?.Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(s) || s.Length > 100) return null;
        var parts = s.Split('.');
        return parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit)) ? parts.Select(BigInteger.Parse).ToArray() : null;
    }
}

// ---- Updates/UpdateProblem.cs

/// <summary>Why an update didn't happen. The player sees <see cref="UpdateProblems.Text"/>.</summary>
public enum UpdateProblem { Network, NotFound, Mismatch, UnsafeAddress, UnsafePack, BadPack, NeedsNewerPenumbra, NoSpace, Disk, FolderInUse, PenumbraRefused, PenumbraSilent }

public sealed class UpdateException(UpdateProblem problem, string? detail = null, Exception? inner = null)
    : Exception(detail == null ? problem.ToString() : $"{problem}: {detail}", inner)
{
    public UpdateProblem Problem { get; } = problem;
}

public static class UpdateProblems
{
    public static string Text(UpdateProblem p) => p switch
    {
        UpdateProblem.Network => "solona.art couldn't be reached",
        UpdateProblem.NotFound => "the file isn't on solona.art right now",
        UpdateProblem.Mismatch => "the download didn't match what solona.art announced",
        UpdateProblem.UnsafeAddress => "the download led somewhere other than solona.art",
        UpdateProblem.UnsafePack => "the mod file holds something Hebe won't unpack",
        UpdateProblem.BadPack => "the mod file is damaged",
        UpdateProblem.NeedsNewerPenumbra => "it needs a newer Penumbra",
        UpdateProblem.NoSpace => "there isn't enough disk space",
        UpdateProblem.Disk => "a file couldn't be written",
        UpdateProblem.FolderInUse => "the mod's folder is in use",
        UpdateProblem.PenumbraRefused => "Penumbra couldn't load the new version, so the old one is back",
        UpdateProblem.PenumbraSilent => "Penumbra didn't answer, so the old version is back",
        _ => "something went wrong",
    };

    /// <summary>Whether the same file would fail the same way: it is then tried once a day, not at every check.</summary>
    public static bool IsAboutTheFile(UpdateProblem p) => p is not (UpdateProblem.Network or UpdateProblem.NoSpace or UpdateProblem.Disk or UpdateProblem.FolderInUse or UpdateProblem.PenumbraSilent);
}

// ---- Gui/ModViews.cs

/// <param name="HeldUp">It has been held up for a while and the player was told; the text says by what.</param>
public sealed record JobProgress(string Text, bool CanSkipTheWait, bool HeldUp);

/// <summary>What is known about one mod when its view is made.</summary>
public sealed record ModFacts(InstalledMod Mod, MatchResult Match, ModRecord? Record, bool IsNewer, bool TriedToday, UpdateProblem? Problem, JobProgress? Job)
{
    /// <summary>For a copy from Heliosphere: what is remembered by its ID, the choice in effect, and a move that didn't go through.</summary>
    public HeliosphereRecord? Copy { get; init; }
    public UpdateMode? Choice { get; init; }
    public UpdateMode Mode { get; init; }
    public HeldMove? Held { get; init; }
}

/// <summary>Turns what Hebe knows into the words and buttons on a mod's page.</summary>
public static class ModViews
{
    /// <summary>Null for a mod Hebe has nothing to say about.</summary>
    public static ModView? Of(ModFacts f, string source)
    {
        var (mod, record) = (f.Mod, f.Record);
        string name = Short(mod.Name);
        if (f.Match is MatchResult.None) return null;
        if (record?.Refused == true) return new ModView(mod.Folder, name, "Hebe leaves this copy alone, as you asked.") { CanAskAgain = true };
        if (mod.Heliosphere != null) return OfCopy(f, ((MatchResult.Found)f.Match).Offer, name);
        // a question is only worth asking when the answer would change something
        if (f.Match is MatchResult.Suggest { Offers: var offers })
            return !f.IsNewer ? null : new ModView(mod.Folder, name, offers.Count == 1 ? $"Is this {Shown(offers[0], mod)} from {source}?" : $"Is this one of these mods from {source}?") { Suggestions = offers };
        var offer = ((MatchResult.Found)f.Match).Offer;
        if (!offer.Auto) return new ModView(mod.Folder, name, "Hebe can't update this mod by itself.") { Page = offer.Page };
        if (UpdateRules.AsksAuthor(mod.Author, offer) && record?.AuthorAccepted != true)
            return !f.IsNewer ? null : new ModView(mod.Folder, name, $"This copy says it is by {Short(mod.Author)}, not {offer.Author}. Update it from {source}?") { AsksAuthor = true };

        var view = new ModView(mod.Folder, name, "") { HasChoice = true, Choice = record?.Choice, UpdateWaiting = f.IsNewer && record?.Choice != UpdateMode.Never };
        if (f.Job is { } job)
            return job.HeldUp ? view with { Text = job.Text }
                              : view with { Text = "Hebe: " + job.Text, CanUpdate = job.CanSkipTheWait };
        if (f.Problem is { } p) return view with { Text = $"Hebe: the update didn't work: {UpdateProblems.Text(p)}.", CanUpdate = !f.TriedToday, Page = offer.Page };
        if (f.TriedToday) return view with { Text = "Hebe: the update didn't work today. Hebe tries again tomorrow.", Page = offer.Page };
        if (f.IsNewer)
            return view with { Text = VersionText.Compare(offer.Version, mod.Version) > 0 ? $"Hebe: {offer.Version} is available" : "Hebe: a new version is available", CanUpdate = true };
        string version = Short(mod.Version);
        return view with { Text = version.Length > 0 ? $"Hebe: up to date ({version})" : "Hebe: up to date", CanReinstall = true };
    }

    /// <summary>One of Solona's mods that Heliosphere still keeps. Newer here means the site's version may take its place.</summary>
    private static ModView? OfCopy(ModFacts f, Offer offer, string name)
    {
        var view = new ModView(f.Mod.Folder, name, "Heliosphere keeps this mod up to date, as you chose.") { HasChoice = true, Choice = f.Choice };
        if (f.Mode == UpdateMode.Never) return view;
        if (!f.IsNewer) return null;
        if (f.Job is { } job) return view with { Text = job.HeldUp ? job.Text : "Hebe: " + job.Text, CanMove = job.CanSkipTheWait && !job.HeldUp };
        if (f.Problem is { } p) return view with { Text = $"Hebe: the update didn't work: {UpdateProblems.Text(p)}.", CanMove = !f.TriedToday, Page = offer.Page };
        if (f.TriedToday) return view with { Text = "Hebe: the update didn't work today. Hebe tries again tomorrow.", Page = offer.Page };
        if (f.Held is { Missing.Count: 0 }) return view with { Text = "Hebe: the move to solona.art didn't work.", CanMove = true };
        if (f.Held is { Missing: var missing })
            return view with
            {
                Text = $"This mod is also on solona.art, but that version doesn't have options you use: {string.Join("; ", missing.Select(Lost))}. Hebe leaves it with Heliosphere unless you move it.",
                CanMove = true, Missing = missing.ToList(),
            };
        return view with
        {
            Text = f.Copy?.Moved == true ? "Hebe has moved this mod to solona.art before, so it leaves this copy with Heliosphere."
                                         : "This mod is also on solona.art. Hebe can keep it up to date from there instead of Heliosphere.",
            CanMove = true,
        };
    }

    private static string Lost(LostChoice l) => $"{Short(l.Group)}: {(l.Option == null ? "nothing chosen" : Short(l.Option))}";

    /// <summary>
    /// The picture for a mod's page. A wrong picture harms nothing, so unlike an update it doesn't wait for the player to say
    /// the mod is the site's: the same name and author as exactly one of the site's mods is enough.
    /// </summary>
    public static Picture? PictureOf(InstalledMod mod, MatchResult match, ModRecord? record) => record?.Refused == true || mod.Heliosphere != null ? null : match switch
    {
        MatchResult.Found { Offer: var o } when !UpdateRules.AsksAuthor(mod.Author, o) || record?.AuthorAccepted == true => o.Picture,
        MatchResult.Suggest { Offers: [var only] } when FeedText.Clean(mod.Author).Length > 0 => only.Picture,   // a named author was already compared
        _ => null,
    };

    public static string NameOf(IReadOnlyDictionary<string, InstalledMod> mods, string folder) => Short(mods.TryGetValue(folder, out var m) ? m.Name : folder);
    public static string Shown(Offer offer, InstalledMod mod) => Short(offer.DisplayName.Length > 0 ? offer.DisplayName : mod.Name);

    /// <summary>Names come from mod files, so they are cleaned and cut before they are shown.</summary>
    public static string Short(string text)
    {
        text = FeedText.Clean(text);
        return FeedText.Length(text) <= 100 ? text : string.Concat(text.EnumerateRunes().Take(99)) + "…";
    }
}

// ---- Views.cs

/// <summary>Everything Hebe draws on one mod's page. Made on the game thread, read by the drawing code, never changed.</summary>
public sealed record ModView(string Folder, string Name, string Text)
{
    public bool CanUpdate { get; init; }
    public bool CanReinstall { get; init; }
    /// <summary>A copy from Heliosphere that solona.art can take over, and the choices that would be lost, by exact name.</summary>
    public bool CanMove { get; init; }
    public IReadOnlyList<LostChoice> Missing { get; init; } = [];
    public bool AsksAuthor { get; init; }
    public bool CanAskAgain { get; init; }
    public IReadOnlyList<Offer> Suggestions { get; init; } = [];
    public string? Page { get; init; }
    /// <summary>Whether the page offers a choice for this mod, and what it is now.</summary>
    public bool HasChoice { get; init; }
    public UpdateMode? Choice { get; init; }
    /// <summary>There is an update to install, and the player hasn't said never: the picture says so.</summary>
    public bool UpdateWaiting { get; init; }
    public bool NeedsAnswer => AsksAuthor || Suggestions.Count > 0;
}

// ---- SettingsCarry.cs

/// <summary>A choice the new version has no place for. A null option: nothing was ticked, and the group now always has one chosen.</summary>
public sealed record LostChoice(string Group, string? Option);

// ---- Workspace.cs

public static class Workspace
{
    public static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }
}

// ---- HttpFetcher.cs

public static class HttpFetcher
{
    public static bool IsSafe(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
                                          && string.Equals(uri.Host, "solona.art", StringComparison.OrdinalIgnoreCase);
}

// ---- Updater.cs: its rule, with what it reads and starts passed in

public enum Stage { Queued, Downloading, Ready, Swapping }

public sealed class Job(InstalledMod mod, Offer offer, bool asked)
{
    public InstalledMod Mod = mod;
    public Offer Offer = offer;
    public bool Asked = asked;
    public IReadOnlyList<LostChoice> Agreed = [];
    public Stage Stage;
    public bool Skippable;
    public DateTime NextTry;
}

public sealed class Feed(SolonaFeed feed)
{
    public string Id => "solona.art";
    public string DisplayName => "solona.art";
    public UpdateMode DefaultMode => UpdateMode.Automatic;
    public MatchResult Match(InstalledMod mod, string? confirmedKey) => feed.Match(mod, confirmedKey);
}

public sealed class Said { public readonly List<(string Folder, string Name)> News = []; public void Available(List<(string, string)> news) => News.AddRange(news); }

public sealed class Rule(Feed source, Configuration config, IEnumerable<InstalledMod> installed, IEnumerable<Job> running, DateTime at)
{
    public readonly List<Job> jobs = running.ToList();
    public readonly Said notices = new();
    private readonly Dictionary<string, InstalledMod> mods = installed.ToDictionary(m => m.Folder);
    private readonly Dictionary<string, UpdateProblem> problems = [];
    private readonly Dictionary<string, DateTime> notBefore = [];
    private readonly HashSet<(string, string)> announced = [];
    private bool saveWanted, viewsWanted;
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);
    private (Func<DateTime> Now, int _) env => (() => at, 0);

    public void Decide() => Decide(mods.Values);
    public void Press(string folder, IReadOnlyList<LostChoice>? agreed = null) => Ask(folder, agreed);
    private void Remove(Job job) => jobs.Remove(job);

    public ModFacts Facts(InstalledMod mod, JobProgress? progress = null, UpdateProblem? problem = null)
    {
        config.Mods.TryGetValue(mod.Folder, out var r);
        var match = source.Match(mod, r?.ConfirmedKey);
        var offer = (match as MatchResult.Found)?.Offer;
        bool newer = match switch { MatchResult.Found f => IsNewer(mod, f.Offer), MatchResult.Suggest s => s.Offers.Any(o => IsNewer(mod, o)), _ => false };
        var facts = new ModFacts(mod, match, r, newer, offer != null && TriedToday(mod.Folder, offer), problem, progress);
        if (mod.Heliosphere is { } copy)
            facts = facts with
            {
                Copy = config.Heliosphere.GetValueOrDefault(copy.Id), Choice = ChoiceOf(mod.Folder, copy.Id), Mode = ModeOf(mod), Held = offer == null ? null : Held(copy, offer),
            };
        return facts;
    }

    private void Decide(IEnumerable<InstalledMod> which)
    {
        var news = new List<(string, string)>();
        foreach (var mod in which.ToList())
        {
            config.Mods.TryGetValue(mod.Folder, out var known);
            if (known?.Refused == true) continue;
            if (mod.Heliosphere is { } copy) { DecideMove(mod, copy); continue; }
            var match = source.Match(mod, known?.ConfirmedKey);
            // a copy still to be asked about is remembered too, so a new pack with the same version is noticed there as well
            var offer = match switch { MatchResult.Found f => f.Offer, MatchResult.Suggest { Offers: [var only] } => only, _ => null };
            if (offer is not { Auto: true }) continue;
            bool newer = IsNewer(mod, offer);
            if (Baseline(known, offer) == null) { known ??= Record(mod.Folder); (known.BaselineSha, known.BaselineKey, saveWanted) = (offer.Sha256, offer.Key, true); }
            if (!newer || match is not MatchResult.Found || (UpdateRules.AsksAuthor(mod.Author, offer) && known?.AuthorAccepted != true)) continue;
            var mode = ModeOf(mod);
            if (mode == UpdateMode.Automatic) Enqueue(mod, offer, false);
            else if (mode == UpdateMode.NotifyOnly && announced.Add((mod.Folder, offer.Sha256))) news.Add((mod.Folder, ModViews.Shown(offer, mod)));
        }
        if (news.Count > 0) notices.Available(news);
        viewsWanted = true;
    }

    /// <summary>
    /// A copy from Heliosphere moves by itself only while everything speaks for it. Nothing is said under "Notify only":
    /// Heliosphere keeps the copy up to date, so its page is enough.
    /// </summary>
    private void DecideMove(InstalledMod mod, HeliosphereCopy copy)
    {
        var offer = MoveOffer(mod);
        if (offer == null) { Drop(mod.Folder); return; }
        if (offer.AskBeforeMove || ModeOf(mod) != UpdateMode.Automatic) { DropUnasked(j => j.Mod.Folder == mod.Folder); return; }
        // a second folder of a mod that has just moved keeps its place in the batch
        if ((config.Heliosphere.TryGetValue(copy.Id, out var r) && r.Moved && !jobs.Any(j => j.Mod.Folder == mod.Folder)) || Held(copy, offer) != null) return;
        Enqueue(mod, offer, false);
    }

    /// <summary>The site's pack for a copy, unless it is older or Hebe can't install it.</summary>
    private Offer? MoveOffer(InstalledMod mod) => source.Match(mod, null) is MatchResult.Found { Offer: { Auto: true } offer } && UpdateRules.CanMove(mod, offer) ? offer : null;

    private HeldMove? Held(HeliosphereCopy copy, Offer offer) =>
        config.Heliosphere.TryGetValue(copy.Id, out var r) && r.Held.TryGetValue(copy.MarkerSha, out var h) && h.Pack == offer.Sha256 ? h : null;

    private HeliosphereRecord Copy(string id)
    {
        if (!config.Heliosphere.TryGetValue(id, out var r)) config.Heliosphere[id] = r = new HeliosphereRecord();
        return r;
    }

    private bool IsNewer(InstalledMod mod, Offer offer)
    {
        if (mod.Heliosphere != null) return UpdateRules.CanMove(mod, offer);
        config.Mods.TryGetValue(mod.Folder, out var r);
        return UpdateRules.IsNewer(mod.Version, offer, Baseline(r, offer), r?.InstalledSha);
    }

    /// <summary>A hash remembered for another of the source's mods says nothing about this one.</summary>
    private static string? Baseline(ModRecord? r, Offer offer) => r?.BaselineKey == null || r.BaselineKey == offer.Key ? r?.BaselineSha : null;

    private UpdateMode ModeOf(InstalledMod mod) => UpdateRules.Effective(ChoiceOf(mod.Folder, mod.Heliosphere?.Id), SourceMode, source.DefaultMode);
    /// <summary>A copy's choice is kept by its ID; one made before Heliosphere took the folder over still counts until then.</summary>
    private UpdateMode? ChoiceOf(string folder, string? id) =>
        (id != null && config.Heliosphere.TryGetValue(id, out var c) ? c.Choice : null) ?? (config.Mods.TryGetValue(folder, out var r) ? r.Choice : null);
    private UpdateMode? SourceMode => config.SourceModes.TryGetValue(source.Id, out var m) && m != UpdateMode.Never ? m : null;

    private bool TriedToday(string folder, Offer offer) =>
        config.Mods.TryGetValue(folder, out var r) && r.TriedSha == offer.Sha256 && r.TriedAt is { } at && env.Now() - at < Day && env.Now() >= at;

    private void Ask(string folder, IReadOnlyList<LostChoice>? agreed = null)
    {
        if (jobs.Find(j => j.Mod.Folder == folder) is { } job)
        {
            job.Asked = true;
            job.Agreed = agreed ?? job.Agreed;
            if (job.Skippable) job.NextTry = default;
            return;
        }
        if (!mods.TryGetValue(folder, out var mod)) return;
        config.Mods.TryGetValue(folder, out var r);
        if (mod.Heliosphere != null)
        {
            if (r?.Refused != true && ModeOf(mod) != UpdateMode.Never && MoveOffer(mod) is { } own) Enqueue(mod, own, true, agreed);
            return;
        }
        if (r?.Refused == true || source.Match(mod, r?.ConfirmedKey) is not MatchResult.Found { Offer: { Auto: true } offer }) return;
        if (UpdateRules.AsksAuthor(mod.Author, offer) && r?.AuthorAccepted != true) return;
        Enqueue(mod, offer, true);
    }

    private void Enqueue(InstalledMod mod, Offer offer, bool asked, IReadOnlyList<LostChoice>? agreed = null)
    {
        if (TriedToday(mod.Folder, offer) || (!asked && notBefore.TryGetValue(mod.Folder, out var t) && env.Now() < t)) return;
        if (jobs.Find(j => j.Mod.Folder == mod.Folder) is { } job)
        {
            if (job.Offer.Sha256 == offer.Sha256 || job.Stage == Stage.Swapping) return;
            asked |= job.Asked;
            agreed ??= job.Agreed;
            Remove(job);   // a newer pack came out meanwhile
        }
        problems.Remove(mod.Folder);
        jobs.Add(new Job(mod, offer, asked) { Agreed = agreed ?? [] });
        viewsWanted = true;
    }

    private ModRecord Record(string folder)
    {
        if (!config.Mods.TryGetValue(folder, out var r)) { config.Mods[folder] = r = new ModRecord(); saveWanted = true; }
        return r;
    }

    private void Drop(string folder) { if (jobs.Find(j => j.Mod.Folder == folder && j.Stage != Stage.Swapping) is { } job) Remove(job); }
    private void DropUnasked(Func<Job, bool> which) { foreach (var j in jobs.Where(j => !j.Asked && j.Stage != Stage.Swapping && which(j)).ToList()) Remove(j); }
}

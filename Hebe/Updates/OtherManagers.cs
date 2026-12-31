using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hebe.Core;

namespace Hebe.Updates;

/// <summary>Which mods are Heliosphere's, and so left alone. The marker file is enough, and an unreadable folder counts. Exception: <see cref="OwnCopy"/> (ADR 0004).</summary>
public sealed partial class OtherManagers(UpdateSources sources)
{
    public const string HeliosphereFile = "heliosphere.json";
    private const int MaxMarkerBytes = 64 * 1024;

    [GeneratedRegex(@"^https?://(www\.)?heliosphere\.app(/|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Website();

    /// <param name="website">The mod's own Website: a folder Hebe moved keeps its "hs-" name, but leads to its site.</param>
    public bool IsManaged(string folder, string? website = null) => HasMarker(folder) || (HasPrefix(folder) && sources.ByWebsite(website) == null);

    public static bool HasPrefix(string folder) => Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)).StartsWith("hs-", StringComparison.OrdinalIgnoreCase);

    public static bool HasMarker(string folder)
    {
        try { return Directory.EnumerateFileSystemEntries(folder).Any(f => string.Equals(Path.GetFileName(f), HeliosphereFile, StringComparison.OrdinalIgnoreCase)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>Null unless marker, meta.json and website all say it is by a site's own author: a marker can lie in another author's mod.</summary>
    public HeliosphereCopy? OwnCopy(string folder)
    {
        if (ReadMarker(folder) is not { } bytes || PackMeta.OfFolder(folder) is not { } meta || !Website().IsMatch(meta.Website)) return null;
        try
        {
            using var doc = JsonDocument.Parse(bytes.AsMemory().StartsWithBom() ? bytes.AsMemory(3) : bytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            string Text(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            string id = Text("Id"), name = Text("Name"), version = Text("Version");
            if (sources.ByHeliosphereAuthor(Text("AuthorId")) is not { } site || Text("Variant") != "Default") return null;
            if (id.Trim().Length == 0 || version.Trim().Length == 0 || FeedText.Clean(name).Length == 0 || PlainName(meta.Name) != FeedText.Clean(name)) return null;
            return new HeliosphereCopy(site.Id, id, name, version, Hash(bytes));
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

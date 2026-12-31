using System.Text.Json;

namespace Hebe.Updates;

/// <summary>An option group: what the player can choose. Only a "Single" group is one choice; every other type is a set of ticks.</summary>
public sealed record ModGroup(string Name, bool IsSingle, IReadOnlyList<string> Options, IReadOnlyList<string> Defaults);

/// <summary>Reads the groups of a mod. Penumbra rewrites older formats to 4 when it loads them, so an installed mod always has that one.</summary>
public static class ModGroups
{
    /// <summary>Of a format 4 meta.json.</summary>
    public static List<ModGroup> Read(string json)
    {
        using var doc = Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("Groups", out var groups) && groups.ValueKind == JsonValueKind.Array
            ? Read(groups.EnumerateArray()) : [];
    }

    /// <summary>Of an unpacked pack that Penumbra hasn't loaded yet: before format 4, each group is a file of its own. Null when any can't be read.</summary>
    public static List<ModGroup>? OfPack(string folder)
    {
        try
        {
            if (PackMeta.OfFolder(folder) is not { } meta) return null;
            if (meta.FileVersion >= 4) return Read(PackMeta.ReadShared(Path.Combine(folder, "meta.json")));
            var list = new List<ModGroup>();
            foreach (var file in Directory.EnumerateFiles(folder, "group_*.json").Order(StringComparer.OrdinalIgnoreCase))
            {
                using var doc = Parse(PackMeta.ReadShared(file));
                if (Read([doc.RootElement]) is not [var group]) return null;
                list.Add(group);
            }
            return list;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static JsonDocument Parse(string json) =>
        JsonDocument.Parse(json.TrimStart('\uFEFF'), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });

    private static List<ModGroup> Read(IEnumerable<JsonElement> groups)
    {
        var list = new List<ModGroup>();
        foreach (var g in groups)
        {
            if (g.ValueKind != JsonValueKind.Object || Text(g, "Name") is not { } name) continue;
            var options = g.TryGetProperty("Options", out var o) && o.ValueKind == JsonValueKind.Array
                ? o.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Object ? Text(x, "Name") ?? "" : "").ToList() : [];
            bool single = Text(g, "Type") is null or "Single";
            ulong setting = g.TryGetProperty("DefaultSettings", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetUInt64(out ulong n) ? n : 0;
            var defaults = single
                ? options.Skip((int)Math.Min(setting, (ulong)Math.Max(0, options.Count - 1))).Take(1).ToList()
                : options.Where((_, i) => i < 64 && (setting >> i & 1) != 0).ToList();
            list.Add(new ModGroup(name, single, options, defaults));
        }
        return list;
    }

    private static string? Text(JsonElement e, string name)
    {
        try { return e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null; }
        catch (InvalidOperationException) { return null; }
    }
}

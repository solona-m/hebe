using System.Text.Json;

namespace Hebe.Updates;

/// <summary>An option group: what the player can choose. Only a "Single" group is one choice; every other type is a set of ticks.</summary>
public sealed record ModGroup(string Name, bool IsSingle, IReadOnlyList<string> Options, IReadOnlyList<string> Defaults);

/// <summary>Reads the groups of a format 4 meta.json. Older packs are rewritten to it when Penumbra loads them.</summary>
public static class ModGroups
{
    public static List<ModGroup> Read(string json)
    {
        using var doc = JsonDocument.Parse(json.TrimStart('\uFEFF'), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var list = new List<ModGroup>();
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array) return list;
        foreach (var g in groups.EnumerateArray())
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

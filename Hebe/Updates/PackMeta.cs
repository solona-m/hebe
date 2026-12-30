using System.Text;
using System.Text.Json;

namespace Hebe.Updates;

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

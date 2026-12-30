using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Hebe.Tests.Support;

/// <summary>Builds small .pmp packs and mod folders.</summary>
internal sealed class PackBuilder
{
    public string Name = "Iris - by Solona";
    public string Author = "Solona";
    public string Version = "1.0.0";
    public string Website = "https://solona.art/mods/iris/";
    public int FileVersion = 4;
    /// <summary>PenumbraSim refuses to load it.</summary>
    public bool Broken;
    public string[] RequiredFeatures = [];
    public readonly List<JsonObject> Groups = [];
    public readonly List<(string Name, byte[] Data)> Files = [];

    public PackBuilder Group(string name, string type, ulong defaults, params string[] options)
    {
        Groups.Add(new JsonObject
        {
            ["Name"] = name, ["Type"] = type, ["DefaultSettings"] = defaults,
            ["Options"] = new JsonArray(options.Select(o => (JsonNode)new JsonObject { ["Name"] = o }).ToArray()),
        });
        return this;
    }

    public PackBuilder File(string name, string text)
    {
        Files.Add((name, System.Text.Encoding.UTF8.GetBytes(text)));
        return this;
    }

    public string Meta()
    {
        var meta = new JsonObject
        {
            ["FileVersion"] = FileVersion, ["Name"] = Name, ["Author"] = Author, ["Version"] = Version, ["Website"] = Website,
            ["RequiredFeatures"] = new JsonArray(RequiredFeatures.Select(f => (JsonNode)f).ToArray()),
            ["Groups"] = new JsonArray(Groups.Select(g => g.DeepClone()).ToArray()),
        };
        if (Broken) meta["Broken"] = true;
        return meta.ToJsonString();
    }

    public byte[] Zip()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            Put(zip, "meta.json", System.Text.Encoding.UTF8.GetBytes(Meta()));
            foreach (var (name, data) in Files) Put(zip, name, data);
        }
        return ms.ToArray();
    }

    public void Folder(string path)
    {
        Directory.CreateDirectory(path);
        System.IO.File.WriteAllText(Path.Combine(path, "meta.json"), Meta());
        foreach (var (name, data) in Files)
        {
            var file = Path.Combine(path, name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            System.IO.File.WriteAllBytes(file, data);
        }
    }

    public static byte[] Raw(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, data) in entries) Put(zip, name, data);
        return ms.ToArray();
    }

    public static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static void Put(ZipArchive zip, string name, byte[] data)
    {
        using var s = zip.CreateEntry(name).Open();
        s.Write(data);
    }
}

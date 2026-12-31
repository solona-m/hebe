using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Hebe.Core;
using Hebe.Updates;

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

    public const string IrisId = "11111111-2222-3333-4444-555555555555";

    /// <summary>A mod of Solona's as Heliosphere installs it: its names, its website and its marker file.</summary>
    public PackBuilder FromHeliosphere(string name = "Iris", string? version = null, string id = IrisId, string authorId = SolonasAuthorId, string variant = "Default")
    {
        (Name, Website) = ($"[HS] {name} (Default)", "https://heliosphere.app/mod/abcd");
        return File("heliosphere.json", Marker(name, version ?? Version, id, authorId, variant));
    }

    public static string Marker(string name, string version, string id = IrisId, string authorId = SolonasAuthorId, string variant = "Default") =>
        new JsonObject { ["MetaVersion"] = 4, ["Id"] = id, ["Name"] = name, ["Author"] = "Solona", ["AuthorId"] = authorId, ["Version"] = version, ["Variant"] = variant }.ToJsonString();

    /// <summary>As packs were before format 4: each group in a file of its own.</summary>
    public PackBuilder Format3()
    {
        FileVersion = 3;
        for (int i = 0; i < Groups.Count; i++) File($"group_{i + 1:000}_x.json", Groups[i].ToJsonString());
        Groups.Clear();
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

    /// <summary>Her account on Heliosphere.</summary>
    public const string SolonasAuthorId = "917b88b2-a25f-40e0-9abf-fcf2650abb1d";

    /// <summary>For tests that only care about the pack's hash.</summary>
    public static Offer Offer(string sha, string source = "solona.art") => new(source, "iris", "iris", "Iris", "Solona", "2.0.0", 1, sha, true, null);

    public static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static void Put(ZipArchive zip, string name, byte[] data)
    {
        using var s = zip.CreateEntry(name).Open();
        s.Write(data);
    }
}

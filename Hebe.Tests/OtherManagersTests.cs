using Hebe.Core;
using Hebe.Updates;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

public class OtherManagersTests
{
    [Fact] // [AC-hebe-core-14]
    public void HeliospheresFolders_AreRecognised()
    {
        using var t = new TempFolder();
        string Make(string name, string? file = null)
        {
            Directory.CreateDirectory(t[name]);
            if (file != null) File.WriteAllText(Path.Combine(t[name], file), "not even json");
            return t[name];
        }
        Assert.True(OtherManagers.IsManaged(Make("Code", "heliosphere.json")));
        Assert.True(OtherManagers.IsManaged(Make("Code2", "Heliosphere.JSON")));
        Assert.True(OtherManagers.IsManaged(Make("hs-code-1.0-abc")));
        Assert.True(OtherManagers.IsManaged(Make("HS-Other")));
        Assert.True(OtherManagers.IsManaged(t["missing"]));   // can't be read: hands off
        Assert.False(OtherManagers.IsManaged(Make("Iris - by Solona", "meta.json")));
    }

    [Fact] // [EDGE-helio-redirect-5]
    public void HsFolder_WebsiteDecides()
    {
        using var t = new TempFolder();
        string hs = t["hs-iris-1.0-abc"], marked = t["hs-other"];
        Directory.CreateDirectory(hs);
        Directory.CreateDirectory(marked);
        File.WriteAllText(Path.Combine(marked, "heliosphere.json"), "{}");
        Assert.False(OtherManagers.IsManaged(hs, "https://solona.art/mods/iris/"));
        Assert.True(OtherManagers.IsManaged(hs, "https://heliosphere.app/mod/abcd"));
        Assert.True(OtherManagers.IsManaged(hs, ""));
        Assert.True(OtherManagers.IsManaged(marked, "https://solona.art/mods/iris/"));
    }

    private static HeliosphereCopy? Copy(PackBuilder pack, Action<string>? change = null)
    {
        using var t = new TempFolder();
        pack.Folder(t["mod"]);
        change?.Invoke(t["mod"]);
        return OtherManagers.SolonasCopy(t["mod"]);
    }

    [Fact] // [EDGE-helio-redirect-1]
    public void SolonasCopy_OnlyWhenCertain()
    {
        var copy = Copy(new PackBuilder().FromHeliosphere(version: "1.2"))!;
        Assert.Equal((PackBuilder.IrisId, "Iris", "1.2"), (copy.Id, copy.Name, copy.Version));
        Assert.Equal(64, copy.MarkerSha.Length);
        Assert.NotNull(Copy(new PackBuilder().FromHeliosphere(authorId: OtherManagers.SolonasAuthorId.ToUpperInvariant())));
        Assert.Null(Copy(new PackBuilder().FromHeliosphere(authorId: "someone")));
        Assert.Null(Copy(new PackBuilder().FromHeliosphere(variant: "Bigger")));
        Assert.Null(Copy(new PackBuilder().FromHeliosphere(id: "")));
        Assert.Null(Copy(new PackBuilder().FromHeliosphere(version: " ")));
        Assert.Null(Copy(new PackBuilder()));
        void Marker(string dir, string text) => File.WriteAllText(Path.Combine(dir, "heliosphere.json"), text);
        Assert.Null(Copy(new PackBuilder().FromHeliosphere(), d => Marker(d, "{")));
        Assert.Null(Copy(new PackBuilder().FromHeliosphere(), d => Marker(d, "[]")));
        Assert.Null(Copy(new PackBuilder().FromHeliosphere(), d => Marker(d, "")));
        Assert.Null(Copy(new PackBuilder().FromHeliosphere(), d => Marker(d, """{"AuthorId":5,"Name":"\ud83d"}""")));
        Assert.Null(Copy(new PackBuilder().FromHeliosphere(), d => Marker(d, PackBuilder.Marker("Iris", "1.0") + new string(' ', 65 * 1024))));
        Assert.Null(Copy(new PackBuilder().FromHeliosphere(), d => File.Delete(Path.Combine(d, "meta.json"))));
        Assert.NotNull(Copy(new PackBuilder().FromHeliosphere(), d => Marker(d, "\uFEFF" + PackBuilder.Marker("Iris", "1.0"))));
    }

    [Fact] // [EDGE-helio-redirect-2]
    public void MarkerInAnotherMod_IsNotSolonas()
    {
        PackBuilder With(Action<PackBuilder> change) { var p = new PackBuilder().FromHeliosphere(); change(p); return p; }
        Assert.Null(Copy(With(p => p.Name = "Plain Shirts")));
        Assert.Null(Copy(With(p => p.Website = "https://example.com/")));
        Assert.Null(Copy(With(p => p.Website = "https://heliosphere.app.example.com/mod/abcd")));
        Assert.Null(Copy(With(p => p.Website = "")));
        Assert.NotNull(Copy(With(p => p.Name = "[HS] Iris")));
        Assert.NotNull(Copy(With(p => p.Name = "Iris")));
    }
}

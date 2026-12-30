using Hebe.Tests.Support;
using Hebe.Updates;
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
}

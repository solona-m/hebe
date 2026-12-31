using Hebe.Gui;
using Hebe.Penumbra;
using Hebe.Settings;
using Hebe.Sources;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

/// <summary>Keeps the layers of docs/adr/0005, read from the compiled code.</summary>
public class ArchitectureTests
{
    private static readonly Dictionary<string, string[]> MayUse = new()
    {
        ["Hebe.Core"] = [],
        ["Hebe.Penumbra"] = [],
        ["Hebe.Settings"] = ["Hebe.Core"],
        ["Hebe.Sources"] = ["Hebe.Core"],
        ["Hebe.Updates"] = ["Hebe.Core", "Hebe.Settings", "Hebe.Penumbra"],
        ["Hebe.Gui"] = ["Hebe.Core", "Hebe.Updates", "Hebe.Penumbra"],
    };

    private const string Harness = "Hebe.TestHarness";

    private static bool IsOurs(Type t) => t.Assembly == CodeUse.Hebe && t.Namespace?.StartsWith("Hebe") == true;

    [Fact] // [AC-sources-12]
    public void DependenciesPointOneWay()
    {
        var wrong = from use in CodeUse.Uses
                    let user = CodeUse.Outer(use.By)
                    where IsOurs(user) && user != typeof(Plugin) && user.Namespace != Harness
                    from type in CodeUse.TypesOf(use.What)
                    where IsOurs(type) && type.Namespace != user.Namespace && !MayUse[user.Namespace!].Contains(type.Namespace)
                    select $"{user.FullName}.{use.Where} uses {type.FullName}";
        Assert.Empty(wrong.Distinct().Order());
        Assert.True(CodeUse.Uses.Count > 5000);   // the code was read
    }

    [Fact] // [AC-sources-12]
    public void OnlyItsSourceNamesSolona()
    {
        string author = new SolonaArtSource().HeliosphereAuthorId;
        var wrong = from text in CodeUse.Texts
                    let user = CodeUse.Outer(text.By)
                    where text.Value.Contains("solona", StringComparison.OrdinalIgnoreCase) || text.Value.Contains(author, StringComparison.OrdinalIgnoreCase)
                    where user.Namespace != Harness && user.Namespace != "System.Text.RegularExpressions.Generated"   // its patterns are checked at their methods
                          && user != typeof(SolonaArtSource) && user != typeof(SolonaFeed) && !(user == typeof(Configuration) && text.Where == ".cctor")
                    select $"{user.FullName}.{text.Where}: {text.Value}";
        Assert.Empty(wrong);
        Assert.Contains(CodeUse.Texts, t => t.By == typeof(SolonaFeed) && t.Value.Contains("solona"));
    }

    [Fact] // [AC-sources-11]
    public void ReleaseBuildsHaveNoTestHarness()
    {
        bool released = new[] { "CI", "GITHUB_ACTIONS" }.Any(v => Environment.GetEnvironmentVariable(v) == "true");
        Assert.Equal(!released, CodeUse.Hebe.GetTypes().Any(t => t.Namespace == Harness));
    }

    [Fact] // [AC-sources-11]
    public void OnlyPluginUsesTheTestHarness() =>
        Assert.Empty(from use in CodeUse.Uses
                     let user = CodeUse.Outer(use.By)
                     where IsOurs(user) && user != typeof(Plugin) && user.Namespace != Harness
                     from type in CodeUse.TypesOf(use.What)
                     where type.Namespace == Harness
                     select $"{user.FullName}.{use.Where} uses {type.FullName}");

    [Fact] // [AC-hebe-core-15]
    public void OnlyPenumbraIpc_Subscribes() =>
        Assert.Equal([typeof(PenumbraIpc)], CodeUse.Uses.Where(u => u.What.Name == "Subscribe").Select(u => CodeUse.Outer(u.By)).Distinct());

    [Fact] // [AC-hebe-core-15]
    public void Panels_NeverWait()
    {
        string[] slow = ["System.IO.File", "System.IO.Directory", "System.IO.FileStream", "System.Net.Http.HttpClient", "System.Threading.Tasks.Task", "System.Threading.Thread", "Hebe.Penumbra.IPenumbra", "Hebe.Penumbra.PenumbraIpc"];
        Assert.Empty(from use in CodeUse.Uses
                     where CodeUse.Outer(use.By) == typeof(PenumbraPanels)
                     from type in CodeUse.TypesOf(use.What)
                     where slow.Any(s => type.FullName?.StartsWith(s) == true)
                     select $"{use.Where} uses {type}");
    }
}

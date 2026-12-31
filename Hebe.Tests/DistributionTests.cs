using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

public class PluginManifestTests
{
    [Fact] // [AC-hebe-core-12]
    public void Csproj_ManifestFields()
    {
        string c = Repo.Read("Hebe/Hebe.csproj");
        foreach (var s in new[] { "<DalamudApiLevel>15</DalamudApiLevel>", "<AssemblyName>Hebe</AssemblyName>", "<RepoUrl>https://github.com/solona-m/hebe</RepoUrl>",
                                  "<IconUrl>https://dl.solona.info/hebe/icon.png</IconUrl>", "Requires Penumbra", "changes you made to its files are lost", "Solona's mods from Heliosphere move to solona.art; other authors' mods from Heliosphere are left alone." })
            Assert.Contains(s, c);
        Assert.DoesNotContain("PackageReference", c);
        Assert.True(File.Exists(Path.Combine(Repo.Root, "Hebe", "images", "icon.png")));
        Assert.Contains("\"Dalamud.NET.Sdk\": \"15.0.0\"", Repo.Read("global.json"));
    }
}

public class ReadmeTests
{
    [Fact] // [AC-hebe-core-12]
    public void Readme_SaysWhatPlayersNeed()
    {
        string r = Regex.Replace(Repo.Read("README.md"), @"\s+", " ");
        foreach (var s in new[] { "https://dl.solona.info/repo.json", "Penumbra", "Heliosphere", "Notify only", "files you added", "no backup", "MIT", "testing-<n>", "PLUGINS_REPO_TOKEN", "asks for a mod's picture when you open its page", "Show pictures from solona.art",
                                  "move to solona.art and update from there", "Other authors' mods from Heliosphere are left alone", "To keep a mod with Heliosphere, set it to **Never**" })
            Assert.Contains(s, r);
    }

    [Fact] // [AC-hebe-core-12]
    public void Readme_LinksAreAbsolute()
    {
        string r = Repo.Read("README.md");   // the mirror shows it at another address
        var targets = Regex.Matches(r, @"\]\(\s*<?([^)\s>]+)").Select(m => m.Groups[1].Value).Concat(Regex.Matches(r, @"(?:href|src)\s*=\s*[""']([^""']+)").Select(m => m.Groups[1].Value)).ToList();
        Assert.NotEmpty(targets);
        Assert.All(targets, t => Assert.StartsWith("https://", t));
    }
}

[Trait("Speed", "Slow")]
public class GetDalamudScriptTests
{
    private static int Run(TempFolder t, string sha)
    {
        // called as the workflows call it: without an exit code of its own, the step would end there. A file address, so nothing is downloaded.
        string step = $"& '{Path.Combine(Repo.Root, "tools", "get-dalamud.ps1")}' -Folder '{t["out"]}' -Url '{new Uri(t["in.zip"]).AbsoluteUri}' -Sha256 {sha}\nif ($LASTEXITCODE -ne 0) {{ exit $LASTEXITCODE }}\n'went on'";
        var psi = new ProcessStartInfo("powershell.exe") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", step })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string said = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(p.ExitCode == 0, said.Contains("went on"));
        if (p.ExitCode != 0) Assert.Contains("get-dalamud: hash", err.Result);
        return p.ExitCode;
    }

    [Fact] // [AC-sources-12] [EDGE-sources-33]
    public void WrongHash_Fails()
    {
        using var t = new TempFolder();
        byte[] zip = PackBuilder.Raw(("Dalamud.dll", [1, 2, 3]));
        File.WriteAllBytes(t["in.zip"], zip);
        Assert.Equal(1, Run(t, new string('0', 64)));
        Assert.False(Directory.Exists(t["out"]));
        Assert.Equal(0, Run(t, PackBuilder.Sha(zip)));
        Assert.True(File.Exists(Path.Combine(t["out"], "Dalamud.dll")));
        Assert.False(File.Exists(t["out.zip"]));
    }
}

[Trait("Speed", "Slow")]
public class PackageCheckScriptTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("hebe-pkg-").FullName;

    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); // git objects are read-only
        Directory.Delete(dir, true);
    }

    private string Zip(string? internalName = "Hebe", string version = "2612.1.0.0", string? changelog = null, bool dll = true, int padBytes = 0, string? extra = null)
    {
        string path = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".zip");
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        if (internalName != null)
        {
            var manifest = new Dictionary<string, object?> { ["InternalName"] = internalName, ["AssemblyVersion"] = version };
            if (changelog != null) manifest["Changelog"] = changelog;
            using var w = new StreamWriter(z.CreateEntry("Hebe.json").Open());
            w.Write(JsonSerializer.Serialize(manifest));
        }
        if (dll) using (var s = z.CreateEntry("Hebe.dll", CompressionLevel.NoCompression).Open()) s.Write(new byte[16 + padBytes]);
        if (extra != null) using (var s = z.CreateEntry(extra).Open()) s.Write(new byte[8]);
        return path;
    }

    /// <summary>As a person would run it: <c>-File</c>, no <c>-RepoRoot</c>.</summary>
    private static (int Code, string Err) RunFile(string script, string zip, string version)
    {
        var psi = new ProcessStartInfo("powershell.exe") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Zip", zip, "-Version", version, "-MaxBytes", "1048576" })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, err);
    }

    private static (int Code, string Err) Run(string zip, string version, string changelog = "", string max = "1MB",
                                              string? script = null, bool allowDirty = true)
    {
        script ??= Path.Combine(Repo.Root, "tools", "check-package.ps1");
        var psi = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false,
        };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
                                  $"& '{script}' -Zip '{zip}' -Version '{version}' -Changelog '{changelog}' -MaxBytes {max} "
                                  + (allowDirty ? "-AllowDirty" : "") + "; exit $LASTEXITCODE" })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, err);
    }

    [Fact] // [AC-hebe-core-12]
    public void Good_Passes() => Assert.Equal(0, Run(Zip(), "2612.1.0.0").Code);

    [Fact] // [AC-hebe-core-12]
    public void Changelog_MustMatch()
    {
        Assert.Equal(0, Run(Zip(changelog: "Fixes"), "2612.1.0.0", "Fixes").Code);
        var (code, err) = Run(Zip(changelog: "Old"), "2612.1.0.0", "Fixes");
        Assert.Equal(1, code);
        Assert.Contains("Changelog", err);
    }

    [Theory] // [AC-hebe-core-12]
    [InlineData("Other", "2612.1.0.0", true, "InternalName")]
    [InlineData("Hebe", "2612.9.0.0", true, "AssemblyVersion")]
    [InlineData("Hebe", "2612.1.0.0", false, "Hebe.dll")]
    [InlineData(null, "2612.1.0.0", true, "Hebe.json")]
    public void Bad_Fails_NamingTheCheck(string? name, string version, bool dll, string check)
    {
        var (code, err) = Run(Zip(name, version, dll: dll), "2612.1.0.0");
        Assert.Equal(1, code);
        Assert.Contains(check, err);
    }

    [Theory] // [AC-hebe-core-12]
    [InlineData("System.Memory.dll")]
    [InlineData("Microsoft.Win32.Registry.dll")]
    public void StrayFile_Fails_NamingStrayFiles(string name)
    {
        var (code, err) = Run(Zip(extra: name), "2612.1.0.0");
        Assert.Equal(1, code);
        Assert.Contains("stray files", err);
        Assert.Contains(name, err);
    }

    [Fact] // [AC-sources-11] [EDGE-sources-34]
    public void TestHarness_Fails()
    {
        string path = Path.Combine(dir, "harness.zip");
        File.Copy(Zip(dll: false), path);
        using (var z = ZipFile.Open(path, ZipArchiveMode.Update))
        using (var s = z.CreateEntry("Hebe.dll").Open()) s.Write([0, 200, .. "Hebe.TestHarness"u8, 0]);
        var (code, err) = Run(path, "2612.1.0.0");
        Assert.Equal(1, code);
        Assert.Contains("test harness", err);
    }

    [Fact] // [AC-hebe-core-12]
    public void DirtyTree_Fails_UnlessAllowDirty()
    {
        string repo = Path.Combine(dir, "repo");
        Directory.CreateDirectory(Path.Combine(repo, "tools"));
        string script = Path.Combine(repo, "tools", "check-package.ps1");
        File.Copy(Path.Combine(Repo.Root, "tools", "check-package.ps1"), script);
        Git(repo, "init", "-q");
        Git(repo, "add", "-A");
        Git(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
        File.WriteAllText(Path.Combine(repo, "new.txt"), "x");
        var (code, err) = Run(Zip(), "2612.1.0.0", script: script, allowDirty: false);
        Assert.Equal(1, code);
        Assert.Contains("clean", err);
        Assert.Equal(0, Run(Zip(), "2612.1.0.0", script: script, allowDirty: true).Code);
        Git(repo, "add", "-A");
        Git(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "file");
        Assert.Equal(0, Run(Zip(), "2612.1.0.0", script: script, allowDirty: false).Code);
    }

    [Fact] // [AC-hebe-core-12]
    public void CleanTree_Passes_WithoutRepoRoot_UnderWindowsPowerShell()
    {
        string repo = Path.Combine(dir, "clean");
        Directory.CreateDirectory(Path.Combine(repo, "tools"));
        string script = Path.Combine(repo, "tools", "check-package.ps1");
        File.Copy(Path.Combine(Repo.Root, "tools", "check-package.ps1"), script);
        Git(repo, "init", "-q");
        Git(repo, "add", "-A");
        Git(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
        string zip = Zip();   // outside the repo, so the tree stays clean
        var (code, err) = RunFile(script, zip, "2612.1.0.0");
        Assert.True(code == 0, err);
        File.WriteAllText(Path.Combine(repo, "new.txt"), "x");
        var (dirtyCode, dirtyErr) = RunFile(script, zip, "2612.1.0.0");
        Assert.Equal(1, dirtyCode);
        Assert.Contains("clean", dirtyErr);
    }

    private static void Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact] // [AC-hebe-core-12]
    public void Oversize_Fails() => Assert.Contains("size", Run(Zip(padBytes: 3000), "2612.1.0.0", max: "1000").Err);
}

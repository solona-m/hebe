using Hebe.Core;
using Hebe.Settings;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

public class SettingsStoreTests
{
    private sealed class World : IDisposable
    {
        public readonly TempFolder Temp = new();
        public DateTime Now = new(2037, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        public string File => Temp["hebe.json"];
        public SettingsStore Open() => new(File, ["one", "two"], () => Now, _ => { });
        public Configuration OnDisk() => Configuration.Parse(System.IO.File.ReadAllBytes(File));
        public void Dispose() => Temp.Dispose();
    }

    [Fact] // [AC-sources-1] [EDGE-sources-36]
    public void LockedFile_NothingSaved_LoadedLater()
    {
        using var w = new World();
        File.WriteAllText(w.File, """{"SourceModes":{"one":"NotifyOnly"}}""");
        SettingsStore s;
        using (new FileStream(w.File, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            s = w.Open();
            Assert.False(s.Loaded);
            Assert.False(s.SaveNow());
            w.Now += TimeSpan.FromSeconds(10);
            s.Tick();
            Assert.False(s.Loaded);
        }
        s.Tick();
        Assert.False(s.Loaded);   // not tried at every frame
        w.Now += SettingsStore.LoadAgain;
        s.Tick();
        Assert.True(s.Loaded);
        Assert.Equal(UpdateMode.NotifyOnly, s.Current.SourceModes["one"]);
        Assert.False(File.Exists(w.File + ".bad"));
    }

    [Fact] // [AC-sources-1] [EDGE-sources-38]
    public void AccessDenied_IsNotAFreshInstall()
    {
        using var w = new World();
        Directory.CreateDirectory(w.File);   // opening a folder is denied
        Assert.False(w.Open().Loaded);
    }

    [Fact] // [AC-sources-1]
    public void NoFolder_IsAFreshInstall()
    {
        using var w = new World();
        var s = new SettingsStore(w.Temp[@"none\hebe.json"], ["one"], () => w.Now, _ => { });
        Assert.True(s.Loaded);
        Assert.Empty(s.Current.SourceModes);
        Assert.False(Directory.Exists(w.Temp["none"]));
        Assert.True(s.SaveNow());
    }

    [Fact] // [EDGE-sources-7] [EDGE-sources-37]
    public void NoBadCopy_NoSave()
    {
        using var w = new World();
        File.WriteAllText(w.File, "{ half a fi");
        Directory.CreateDirectory(w.File + ".bad");   // in the way
        var s = w.Open();
        Assert.Equal([UpdateMode.NotifyOnly, UpdateMode.NotifyOnly], s.Current.SourceModes.Values);
        Assert.True(s.Current.HidePictures);
        Assert.False(s.SaveNow());
        Assert.Equal("{ half a fi", File.ReadAllText(w.File));
        Directory.Delete(w.File + ".bad");
        Assert.True(s.SaveNow());
        Assert.Equal("{ half a fi", File.ReadAllText(w.File + ".bad"));
        Assert.Equal(2, w.OnDisk().SourceModes.Count);
    }

    [Fact]
    public void FailedSaves_GetRarer_AndCatchUp()
    {
        using var w = new World();
        var s = w.Open();
        s.Edit("a").Choice = UpdateMode.Never;
        Directory.CreateDirectory(w.File);   // in the way, so the whole file is written beside it at each try
        string beside = w.File + ".new";
        int tries = 0;
        for (int i = 0; i < 3600; i++)
        {
            File.Delete(beside);
            s.Tick();
            if (File.Exists(beside)) tries++;
            w.Now += TimeSpan.FromSeconds(1);
        }
        Assert.InRange(tries, 60, 70);
        Assert.False(s.SaveNow());   // the next try is a minute away
        Directory.Delete(w.File);
        Assert.True(s.SaveNow());
        s.Edit("b").Choice = UpdateMode.Never;
        s.Tick();   // the wait is over at once
        Assert.Equal(UpdateMode.Never, w.OnDisk().Mods["b"].Choice);
        Directory.CreateDirectory(beside);
        s.Edit("c").Choice = UpdateMode.Never;
        s.Tick();
        Directory.Delete(beside);
        w.Now += SettingsStore.SaveAgain;
        s.Tick();
        Assert.Equal(UpdateMode.Never, w.OnDisk().Mods["c"].Choice);
    }

    [Fact] // [AC-sources-8]
    public void FailedSave_EveryTenSeconds()
    {
        using var w = new World();
        var s = w.Open();
        s.Edit("a").Choice = UpdateMode.Never;
        Directory.CreateDirectory(w.File + ".new");   // in the way
        s.Tick();
        Directory.Delete(w.File + ".new");
        for (int i = 0; i < 9; i++) { w.Now += TimeSpan.FromSeconds(1); s.Tick(); }
        Assert.False(File.Exists(w.File));
        w.Now += TimeSpan.FromSeconds(1);
        s.Tick();
        Assert.Equal(UpdateMode.Never, w.OnDisk().Mods["a"].Choice);
    }

    [Fact] // [AC-sources-8] [EDGE-sources-24]
    public void Close_TriesOnceMore()
    {
        using var w = new World();
        var s = w.Open();
        s.Edit("a").Refused = true;
        Directory.CreateDirectory(w.File + ".new");
        s.Tick();
        Directory.Delete(w.File + ".new");
        s.Close();
        Assert.True(w.OnDisk().Mods["a"].Refused);
    }

    [Fact]
    public void Unchanged_NotWritten()
    {
        using var w = new World();
        var s = w.Open();
        s.Tick();
        s.Close();
        Assert.False(File.Exists(w.File));
    }
}

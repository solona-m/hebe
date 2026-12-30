using System.Text.RegularExpressions;
using Dalamud.Game.ClientState.Conditions;
using Hebe.Penumbra;
using Hebe.Tests.Support;
using Hebe.Updates;
using Xunit;

namespace Hebe.Tests;

public class GuardTests
{
    [Fact] // [AC-hebe-core-15]
    public void ThrowingCallback_NextSubscriberStillRuns()
    {
        var guard = new Guarded((_, _) => { }, () => DateTime.UtcNow);
        int others = 0;
        // a plain loop, as Dalamud's is
        foreach (var subscriber in new Action<string>[] { guard.Wrap<string>("x", _ => throw new InvalidOperationException()), _ => others++ }) subscriber("mod");
        foreach (var subscriber in new Action[] { guard.Wrap("x", () => throw new InvalidOperationException()), () => others++ }) subscriber();
        foreach (var subscriber in new Action<string, string>[] { guard.Wrap<string, string>("x", (_, _) => throw new InvalidOperationException()), (_, _) => others++ }) subscriber("a", "b");
        Assert.Equal(3, others);
    }

    [Fact] // [EDGE-hebe-core-33]
    public void DrawErrors_AreCaughtAndLimited()
    {
        var now = DateTime.UnixEpoch;
        int logged = 0;
        var guard = new Guarded((_, _) => logged++, () => now);
        var draw = guard.Wrap("draw", () => throw new InvalidOperationException());
        for (int i = 0; i < 600; i++) { draw(); now = now.AddMilliseconds(16); }
        Assert.Equal(2, logged);
    }

    [Fact] // [AC-hebe-core-15]
    public void EveryIpcSubscription_IsGuarded()
    {
        string ipc = Repo.Read("Hebe/Penumbra/PenumbraIpc.cs");
        var listens = Regex.Matches(ipc, @"^\s+Listen\(pi\.(.*)$", RegexOptions.Multiline);
        Assert.Equal(6, listens.Count);
        Assert.All(listens, m => Assert.Contains("guard.Wrap", m.Value));
        Assert.Equal(3, Regex.Count(ipc, @"\.Subscribe\("));   // only in the three Listen helpers
        Assert.Contains("draw = guard.Wrap(", ipc);
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Repo.Root, "Hebe"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(@"\obj\") && !f.EndsWith("PenumbraIpc.cs")))
            Assert.DoesNotContain(".Subscribe(", File.ReadAllText(f));
    }

    [Fact] // [AC-hebe-core-15] [EDGE-hebe-core-33]
    public void PanelsPushTheHebeId_AndNeverWait()
    {
        string panels = Repo.Read("Hebe/Gui/PenumbraPanels.cs");
        Assert.Equal(2, Regex.Count(panels, "ImRaii\\.PushId\\(\"Hebe\"\\)"));
        Assert.DoesNotMatch(@"ImGui\.(PushID|Begin|End|PushTextWrapPos|Text\()", panels);   // only scopes that close themselves, and no text used as a format
        Assert.DoesNotMatch(@"\b(File|Directory|HttpClient|IPenumbra|PenumbraIpc|InvokeFunc|Wait|Result)\b", Regex.Replace(panels, "///.*", ""));
    }

    [Fact] // [EDGE-hebe-core-32]
    public void PenumbraReload_RegistersSectionOnce()
    {
        string ipc = Repo.Read("Hebe/Penumbra/PenumbraIpc.cs");
        Assert.Matches(@"if \(registered \|\| !Usable\) return;\s+registered = true;\s+try \{ registerSection", ipc);
        Assert.Equal(2, Regex.Count(ipc, @"\(usable, registered\) = \(null, false\)"));   // Initialized and Disposed
    }

    [Fact] // [AC-hebe-core-9]
    public void SettingsButton_OpensPenumbraSettings() =>
        Assert.Contains("UiBuilder.OpenConfigUi += penumbra.OpenSettings", Repo.Read("Hebe/Plugin.cs"));

    [Theory] // [AC-hebe-core-11]
    [InlineData(ConditionFlag.InCombat, "in combat")]
    [InlineData(ConditionFlag.BoundByDuty, "in a duty")]
    [InlineData(ConditionFlag.BoundByDuty56, "in a duty")]
    [InlineData(ConditionFlag.BoundByDuty95, "in a duty")]
    [InlineData(ConditionFlag.OccupiedInCutSceneEvent, "in a cutscene")]
    [InlineData(ConditionFlag.WatchingCutscene, "in a cutscene")]
    [InlineData(ConditionFlag.WatchingCutscene78, "in a cutscene")]
    [InlineData(ConditionFlag.BetweenAreas, "loading")]
    [InlineData(ConditionFlag.BetweenAreas51, "loading")]
    public void SafeMoment_EveryFlag(ConditionFlag flag, string why)
    {
        Assert.Equal(why, SafeMoment.WhyNot(f => f == flag, false));
        Assert.Equal("in group pose", SafeMoment.WhyNot(_ => false, true));
        Assert.Null(SafeMoment.WhyNot(_ => false, false));
    }
}

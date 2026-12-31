using System.Text.RegularExpressions;
using Dalamud.Game.ClientState.Conditions;
using Hebe.Core;
using Hebe.Penumbra;
using Hebe.Tests.Support;
using Hebe.Updates;
using Xunit;

namespace Hebe.Tests;

public class GuardTests
{
    [Fact] // [AC-hebe-core-15] [EDGE-hebe-previews-18]
    public void ThrowingCallback_NextSubscriberStillRuns()
    {
        var guard = new Guarded((_, _) => { }, () => DateTime.UtcNow);
        int others = 0;
        // a plain loop, as Dalamud's is
        foreach (var subscriber in new Action<string>[] { guard.Wrap<string>("x", _ => throw new InvalidOperationException()), _ => others++ }) subscriber("mod");
        foreach (var subscriber in new Action[] { guard.Wrap("x", () => throw new InvalidOperationException()), () => others++ }) subscriber();
        foreach (var subscriber in new Action<string, string>[] { guard.Wrap<string, string>("x", (_, _) => throw new InvalidOperationException()), (_, _) => others++ }) subscriber("a", "b");
        foreach (var subscriber in new Action<string, float, float>[] { guard.Wrap<string, float, float>("x", (_, _, _) => throw new InvalidOperationException()), (_, _, _) => others++ }) subscriber("a", 1, 2);
        Assert.Equal(4, others);
    }

    [Fact]
    public void QuietLog_SaysTheSameOnceAMinute()
    {
        var now = DateTime.UnixEpoch.AddDays(1);
        var said = new List<string>();
        var log = new QuietLog(said.Add, () => now);
        for (int i = 0; i < 60; i++) { log.Log("a"); if (i == 0) log.Log("b"); now += TimeSpan.FromSeconds(1); }
        Assert.Equal(["a", "b"], said);
        log.Log("a");
        Assert.Equal(["a", "b", "a"], said);
        now -= TimeSpan.FromHours(1);   // the clock was set back
        log.Log("a");
        Assert.Equal(4, said.Count);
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

    [Fact] // [AC-hebe-core-15] [EDGE-hebe-core-33]
    public void PanelsPushTheHebeId()
    {
        string panels = Repo.Read("Hebe/Gui/PenumbraPanels.cs");
        Assert.Equal(3, Regex.Count(panels, "ImRaii\\.PushId\\(\"Hebe\"\\)"));
        Assert.DoesNotMatch(@"ImGui\.(PushID|Begin|End|PushTextWrapPos|Text\()", panels);   // only scopes that close themselves, and no text used as a format
    }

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

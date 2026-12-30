using Dalamud.Game.ClientState.Conditions;

namespace Hebe.Updates;

/// <summary>When a mod may be swapped: Penumbra may hitch for a moment, and a character may be redrawn.</summary>
public static class SafeMoment
{
    /// <summary>Why not now, in the words the player sees; null when it is fine.</summary>
    public static string? WhyNot(Func<ConditionFlag, bool> has, bool groupPose)
    {
        if (has(ConditionFlag.InCombat)) return "in combat";
        if (has(ConditionFlag.BoundByDuty) || has(ConditionFlag.BoundByDuty56) || has(ConditionFlag.BoundByDuty95)) return "in a duty";
        if (has(ConditionFlag.OccupiedInCutSceneEvent) || has(ConditionFlag.WatchingCutscene) || has(ConditionFlag.WatchingCutscene78)) return "in a cutscene";
        if (has(ConditionFlag.BetweenAreas) || has(ConditionFlag.BetweenAreas51)) return "loading";
        return groupPose ? "in group pose" : null;
    }
}

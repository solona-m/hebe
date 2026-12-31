// What the harness reads from the inside. Compiled only with the harness.
using Hebe.Core;

namespace Hebe.Updates
{
    internal sealed record JobSnapshot(string Folder, string Source, string Key, string Version, JobStage Stage, double Progress, string? Waiting);
    internal sealed record SourceSnapshot(string Id, string Name, UpdateMode Mode, UpdateMode Default, string Status, bool CanCheck, bool HasList);

    /// <param name="Due">Mods whose update would start by itself at the next look.</param>
    internal sealed record UpdaterSnapshot(bool Loaded, bool Recovered, bool Busy, IReadOnlyList<SourceSnapshot> Sources, IReadOnlyList<JobSnapshot> Jobs, IReadOnlyList<ModState> Mods, IReadOnlyList<string> Due);

    public sealed partial class Updater
    {
        internal UpdaterSnapshot Snapshot()
        {
            var states = store.Loaded ? mods.Values.Select(StateOf).ToList() : [];
            return new UpdaterSnapshot(store.Loaded, recovered, swap.Busy,
                sources.All.Select(s => new SourceSnapshot(s.Id, s.DisplayName, ModeOf(s), s.DefaultMode, checks.StatusOf(s.Id), checks.CanAsk(s.Id), s.HasList)).ToList(),
                jobs.Select(j => new JobSnapshot(j.Folder, j.Offer.Source, j.Offer.Key, j.Offer.Version, j.Stage, j.Progress, j.Waiting)).ToList(),
                states,
                states.Where(m => m.Decision.StartsByItself && m.Job == null && !(notBefore.TryGetValue(m.Mod.Folder, out var t) && env.Now() < t)).Select(m => m.Mod.Folder).ToList());
        }
    }
}

namespace Hebe.Gui
{
    public sealed partial class Pictures
    {
        /// <summary>How the picture on the open page is doing; null when it isn't on one.</summary>
        internal (string State, string? Path)? Peek(Picture p) => current is not { } load || load.Picture.Address != p.Address ? null
            : load.Result switch { Result.Ready r => ("ready", r.Path), Result.Failed => ("failed", null), _ => ("loading", null) };
    }
}

using Hebe.Core;
using Hebe.Settings;

namespace Hebe.Updates;

/// <summary>Everything the drawing code shows, as it is right now.</summary>
public sealed record Shown(IReadOnlyDictionary<string, ModView> Mods, IReadOnlyDictionary<string, Picture> Pictures, SettingsView Settings)
{
    public static readonly Shown Nothing = new(new Dictionary<string, ModView>(), new Dictionary<string, Picture>(), SettingsView.Empty);
}

/// <summary>What is known of one mod.</summary>
public sealed record ModState(InstalledMod Mod, Decision Decision, UpdateProblem? Problem, JobProgress? Job);

public sealed class ViewBuilder(UpdateSources sources, SourceChecks checks)
{
    public Shown Make(IEnumerable<ModState> mods, IReadOnlyDictionary<string, UpdateMode> modes, bool showPictures)
    {
        var views = new Dictionary<string, ModView>(StringComparer.OrdinalIgnoreCase);
        var pictures = new Dictionary<string, Picture>(StringComparer.OrdinalIgnoreCase);
        foreach (var (mod, decision, problem, job) in mods)
        {
            if (ModViews.Of(mod, decision, problem, job, sources.NameOf) is { } v) views[mod.Folder] = v;
            if (showPictures && decision.Picture is { } picture) pictures[mod.Folder] = picture;
        }
        var all = sources.All;
        var settings = new SettingsView(
            all.Select(s => new SiteView(s.Id, s.DisplayName, modes[s.Id])).ToList(),
            all is [var only] ? checks.StatusOf(only.Id) : string.Join("\n", all.Select(s => $"{s.DisplayName}: {checks.StatusOf(s.Id)}")),
            all.Any(s => checks.CanAsk(s.Id)),
            views.Values.Where(v => v.NeedsAnswer).Select(v => (v.Folder, v.Name)).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList()) { ShowPictures = showPictures };
        return new Shown(views, pictures, settings);
    }
}

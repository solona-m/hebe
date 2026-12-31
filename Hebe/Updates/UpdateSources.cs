using Hebe.Core;
using Hebe.Settings;

namespace Hebe.Updates;

/// <summary>The sites, and which of them a mod belongs to.</summary>
public sealed class UpdateSources : IDisposable
{
    public UpdateSources(IReadOnlyList<IUpdateSource> all)
    {
        if (all.Any(s => !SourceId.IsValid(s.Id)) || all.DistinctBy(s => s.Id).Count() != all.Count) throw new ArgumentException("bad or repeated site ID");
        All = all;
    }

    public IReadOnlyList<IUpdateSource> All { get; }

    public IUpdateSource? Of(string? id) => All.FirstOrDefault(s => s.Id == id);
    public string NameOf(string id) => Of(id)?.DisplayName ?? id;
    public IUpdateSource? ByWebsite(string? website) => All.FirstOrDefault(s => s.Recognises(website));
    public IUpdateSource? ByHeliosphereAuthor(string authorId) =>
        All.FirstOrDefault(s => s is IHeliosphereMoves m && string.Equals(m.HeliosphereAuthorId, authorId, StringComparison.OrdinalIgnoreCase));

    /// <summary>The mod's own link decides, then the player's answer. Otherwise the sites can only suggest.</summary>
    public MatchResult Match(InstalledMod mod, ModRecord? record)
    {
        if (mod.Heliosphere is { } copy) return (Of(copy.Source) as IHeliosphereMoves)?.MatchCopy(mod) is { } own ? new MatchResult.Found(own) : new MatchResult.None();
        if (ByWebsite(mod.Website) is { } linked) return linked.Match(mod, null);
        if (record?.ConfirmedKey is { } key && Of(record.Source ?? Configuration.FirstSource) is { } confirmed)
        {
            if (!confirmed.HasList) return new MatchResult.None();   // no new question while the answer can't be looked up
            if (confirmed.Match(mod, key) is MatchResult.Found found) return found;
        }
        var offers = All.SelectMany(s => s.Match(mod, null) is MatchResult.Suggest { Offers: var some } ? some : []).ToList();
        return offers.Count > 0 ? new MatchResult.Suggest(offers) : new MatchResult.None();
    }

    public void Dispose() { foreach (var s in All) s.Dispose(); }
}

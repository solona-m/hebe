using Hebe.Updates;

namespace Hebe.Sources;

/// <summary>solona.art, through its update feed.</summary>
public sealed class SolonaArtSource(HttpFetcher http) : IUpdateSource
{
    public static readonly Uri FeedAddress = new("https://solona.art/updates.json");

    private volatile SolonaFeed? feed;

    public string Id => "solona.art";
    public string DisplayName => "solona.art";
    public UpdateMode DefaultMode => UpdateMode.Automatic;

    public async Task Refresh(CancellationToken ct)
    {
        if (await http.GetIfChanged(FeedAddress, SolonaFeed.MaxBytes, ct).ConfigureAwait(false) is not { } body) return;
        try { feed = SolonaFeed.Parse(body); }
        catch (Exception e)
        {
            http.Forget();
            if (e is NewerSchemaException) feed = null;   // change nothing until Hebe can read it
            throw;
        }
    }

    public MatchResult Match(InstalledMod mod, string? confirmedKey) => feed?.Match(mod, confirmedKey) ?? new MatchResult.None();

    public Task Download(Offer offer, string file, IProgress<double>? progress, CancellationToken ct) =>
        http.Download((feed ?? throw new UpdateException(UpdateProblem.NotFound)).Address(offer.DownloadSlug), file, offer.Size, offer.Sha256, progress, ct);
}

using Hebe.Core;

namespace Hebe.Sources;

/// <summary>solona.art, through its update feed.</summary>
public sealed class SolonaArtSource(HttpMessageHandler? handler = null) : IUpdateSource, IHeliosphereMoves
{
    public static readonly IReadOnlyList<string> Hosts = ["solona.art"];
    public static readonly Uri FeedAddress = new("https://solona.art/updates.json");

    private readonly HttpFetcher http = new(Hosts, handler);
    private volatile SolonaFeed? feed;

    public string Id => SolonaFeed.Site;
    public string DisplayName => "solona.art";
    public UpdateMode DefaultMode => UpdateMode.Automatic;
    public string HeliosphereAuthorId => "917b88b2-a25f-40e0-9abf-fcf2650abb1d";
    public bool HasList => feed != null;

    public bool Recognises(string? website) => SolonaFeed.SlugOf(website) != null;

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
    public Offer? MatchCopy(InstalledMod copy) => feed?.MatchCopy(copy);

    public Task Download(Offer offer, string file, IProgress<double>? progress, CancellationToken ct) =>
        http.Download((feed ?? throw new UpdateException(UpdateProblem.NotFound)).Address(offer.DownloadSlug), file, offer.Size, offer.Sha256, progress, ct);

    public Task<byte[]> FetchPicture(Picture picture, CancellationToken ct) => http.Get(new Uri(picture.Address), Picture.MaxBytes, ct);

    public void Dispose() => http.Dispose();
}

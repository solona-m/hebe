using Hebe.Core;
using Hebe.Sources;
using Hebe.Updates;

namespace Hebe.Tests.Support;

/// <summary>A second site that shares no code with solona.art: its list and packs are in memory.</summary>
internal sealed class FakeSite(string id = "other.site", string? heliosphereAuthor = null) : IUpdateSource, IHeliosphereMoves
{
    public sealed record Mod(string Name, string Author, string Version, byte[] Pack, Picture? Picture = null);

    public readonly Dictionary<string, Mod> Mods = [];
    public bool Listed, Down, NewerSchema;
    /// <summary>A check waits here until the test lets it go.</summary>
    public Task? Hangs;
    public Action? DuringDownload;
    public int Checks, Downloads, Pictures, Held;
    public readonly byte[] Image = PictureTests.Jpeg(id: 9);

    public string Id => id;
    public string DisplayName => id;
    public bool HasList => Listed;
    public string HeliosphereAuthorId => heliosphereAuthor ?? "nobody";
    public string LinkOf(string slug) => $"https://{id}/mods/{slug}";

    public FakeSite Publish(string slug, PackBuilder pack, bool picture = false)
    {
        Mods[slug] = new Mod(pack.Name, pack.Author, pack.Version, pack.Zip(), picture ? Picture.Of(id, slug, "0123abcd", $"https://{id}/img/{slug}.jpg", 480, 270) : null);
        return this;
    }

    public bool Recognises(string? website) => website?.StartsWith($"https://{id}/") == true;

    public async Task Refresh(CancellationToken ct)
    {
        Checks++;
        if (Hangs is { IsCompleted: false }) { Held++; await Hangs.WaitAsync(ct); }
        if (Down) throw new UpdateException(UpdateProblem.Network);
        if (NewerSchema) { Listed = false; throw new NewerSchemaException(); }
        Listed = true;
    }

    public MatchResult Match(InstalledMod mod, string? confirmedKey)
    {
        if (!Listed) return new MatchResult.None();
        string? slug = Recognises(mod.Website) ? mod.Website[LinkOf("").Length..] : confirmedKey?.StartsWith(id + "/") == true ? confirmedKey[(id.Length + 1)..] : null;
        if (slug != null && Mods.ContainsKey(slug)) return new MatchResult.Found(Offer(slug));
        if (Recognises(mod.Website)) return new MatchResult.None();
        var fits = Mods.Where(m => m.Value.Name == mod.Name).Select(m => Offer(m.Key)).ToList();
        return fits.Count > 0 ? new MatchResult.Suggest(fits) : new MatchResult.None();
    }

    public Offer? MatchCopy(InstalledMod copy) => Listed ? Mods.Where(m => m.Value.Name == copy.Heliosphere!.Name).Select(m => Offer(m.Key)).SingleOrDefault() : null;

    private Offer Offer(string slug) => Mods[slug] is var m ? new(id, $"{id}/{slug}", slug, m.Name, m.Author, m.Version, m.Pack.Length, PackBuilder.Sha(m.Pack), true, LinkOf(slug)) { Picture = m.Picture } : null!;

    public async Task Download(Offer offer, string file, IProgress<double>? progress, CancellationToken ct)
    {
        Downloads++;
        DuringDownload?.Invoke();
        if (Down) throw new UpdateException(UpdateProblem.Network);
        await File.WriteAllBytesAsync(file, Mods[offer.DownloadSlug].Pack, ct);
    }

    public Task<byte[]> FetchPicture(Picture picture, CancellationToken ct) { Pictures++; return Task.FromResult(Image); }
    public void Dispose() { }

    /// <summary>solona.art alone, never asked for anything.</summary>
    public static UpdateSources OnlySolonaArt(HttpMessageHandler? http = null) => new([new SolonaArtSource(http ?? new FakeHttp(_ => throw new InvalidOperationException("no request expected")))]);
    public static readonly OtherManagers Managers = new(OnlySolonaArt());
}

using System.Net;
using Hebe.Core;
using Hebe.Sources;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

public class HttpFetcherTests
{
    private static readonly Uri Start = new("https://solona.art/dl/iris?update=1");
    private static readonly byte[] Body = [1, 2, 3, 4];

    private static async Task<UpdateProblem?> Problem(FakeHttp http, long size = 4, string? sha = null, string address = "https://solona.art/dl/iris?update=1",
                                                      TimeSpan? stall = null)
    {
        using var t = new TempFolder();
        using var fetcher = new HttpFetcher(SolonaArtSource.Hosts, http, stall);
        try
        {
            await fetcher.Download(new Uri(address), t["pack"], size, sha ?? PackBuilder.Sha(Body), null, default);
            Assert.Equal(Body, File.ReadAllBytes(t["pack"]));
            return null;
        }
        catch (UpdateException e)
        {
            Assert.False(File.Exists(t["pack"]));
            return e.Problem;
        }
    }

    [Fact]
    public async Task GoodDownload_IsKept() => Assert.Null(await Problem(new FakeHttp(_ => FakeHttp.Bytes(Body))));

    [Theory] // [EDGE-hebe-core-12]
    [InlineData("https://evil.example/x")]
    [InlineData("http://solona.art/x")]
    [InlineData("https://solona.art:8443/x")]
    [InlineData("https://user@solona.art/x")]
    [InlineData("https://sub.solona.art/x")]
    public async Task Redirects_OnlyHttpsSolonaArt(string to)
    {
        var http = new FakeHttp(r => r.RequestUri == Start ? FakeHttp.Redirect(to) : FakeHttp.Bytes(Body));
        Assert.Equal(UpdateProblem.UnsafeAddress, await Problem(http));
        Assert.Single(http.Requests);
        Assert.Equal(UpdateProblem.UnsafeAddress, await Problem(http, address: to));
        Assert.Single(http.Requests);
    }

    [Fact] // [EDGE-hebe-core-12]
    public async Task Redirects_AtMostThree()
    {
        FakeHttp Chain(int hops) => new(r =>
        {
            int n = r.RequestUri!.Segments.Last() is var s && int.TryParse(s, out var i) ? i : 0;
            return n < hops ? FakeHttp.Redirect("/r/" + (n + 1)) : FakeHttp.Bytes(Body);
        });
        Assert.Null(await Problem(Chain(3)));
        Assert.Equal(UpdateProblem.UnsafeAddress, await Problem(Chain(4)));
    }

    [Fact] // [EDGE-hebe-core-13]
    public async Task WrongSizeHashOrStatus_KeepsNothing()
    {
        Assert.Equal(UpdateProblem.Mismatch, await Problem(new FakeHttp(_ => FakeHttp.Bytes(Body)), size: 3));
        Assert.Equal(UpdateProblem.Mismatch, await Problem(new FakeHttp(_ => FakeHttp.Bytes(Body)), size: 5));
        Assert.Equal(UpdateProblem.Mismatch, await Problem(new FakeHttp(_ => FakeHttp.Bytes(Body)), sha: FeedTests.Sha1));
        Assert.Equal(UpdateProblem.NotFound, await Problem(new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.NotFound))));
        Assert.Equal(UpdateProblem.Network, await Problem(new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))));
    }

    [Fact] // [EDGE-hebe-core-14]
    public async Task Stall_IsCutOff() => Assert.Equal(UpdateProblem.Network, await Problem(
        new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) }), stall: TimeSpan.FromMilliseconds(50)));

    [Fact] // [AC-hebe-core-9] rule 10
    public async Task Feed_SendsTheETagBack_AndIsCapped()
    {
        var http = new FakeHttp(r =>
        {
            if (r.Headers.IfNoneMatch.Any(t => t.Tag == "\"abc\"")) return new HttpResponseMessage(HttpStatusCode.NotModified);
            var ok = FakeHttp.Bytes(Body);
            ok.Headers.ETag = new("\"abc\"");
            return ok;
        });
        using var f = new HttpFetcher(SolonaArtSource.Hosts, http);
        var address = new Uri("https://solona.art/updates.json");
        Assert.Equal(Body, await f.GetIfChanged(address, 100, default));
        Assert.Null(await f.GetIfChanged(address, 100, default));
        using var small = new HttpFetcher(SolonaArtSource.Hosts, new FakeHttp(_ => FakeHttp.Bytes(new byte[101])));
        await Assert.ThrowsAsync<UpdateException>(() => small.GetIfChanged(address, 100, default));
        Assert.All(http.Requests, r => { Assert.False(r.Headers.Contains("Cookie")); Assert.StartsWith("Hebe/", r.Headers.UserAgent.ToString()); });
    }

    [Fact] // [EDGE-hebe-previews-6] [EDGE-hebe-previews-7]
    public async Task Get_OnlySolonaArt_AndCapped()
    {
        async Task<UpdateProblem?> Get(FakeHttp http, string address = "https://solona.art/img/iris/0-480.jpg?v=0123abcd")
        {
            using var f = new HttpFetcher(SolonaArtSource.Hosts, http);
            try { Assert.Equal(Body, await f.Get(new Uri(address), 4, default)); return null; }
            catch (UpdateException e) { return e.Problem; }
        }
        Assert.Null(await Get(new FakeHttp(_ => FakeHttp.Bytes(Body))));
        Assert.Equal(UpdateProblem.UnsafeAddress, await Get(new FakeHttp(r => r.RequestUri!.Host == "solona.art" && r.RequestUri.Scheme == "https" ? FakeHttp.Redirect("https://evil.example/x") : FakeHttp.Bytes(Body))));
        Assert.Equal(UpdateProblem.UnsafeAddress, await Get(new FakeHttp(r => r.RequestUri!.Scheme == "https" ? FakeHttp.Redirect("http://solona.art/x") : FakeHttp.Bytes(Body))));
        Assert.Equal(UpdateProblem.UnsafeAddress, await Get(new FakeHttp(_ => FakeHttp.Bytes(Body)), "https://evil.example/x"));
        Assert.Equal(UpdateProblem.Mismatch, await Get(new FakeHttp(_ => FakeHttp.Bytes(new byte[5]))));
        Assert.Equal(UpdateProblem.Mismatch, await Get(new FakeHttp(_ =>
        {
            var unsaid = FakeHttp.Bytes(new byte[5]);
            unsaid.Content.Headers.ContentLength = null;
            return unsaid;
        })));
    }

    [Fact] // [EDGE-hebe-previews-20]
    public async Task Get_LeavesTheFeedsETag()
    {
        var http = new FakeHttp(r =>
        {
            var ok = FakeHttp.Bytes(Body);
            ok.Headers.ETag = new(r.RequestUri!.AbsolutePath == "/updates.json" ? "\"feed\"" : "\"picture\"");
            return ok;
        });
        using var f = new HttpFetcher(SolonaArtSource.Hosts, http);
        await f.GetIfChanged(new Uri("https://solona.art/updates.json"), 100, default);
        await f.Get(new Uri("https://solona.art/img/x.jpg"), 100, default);
        await f.GetIfChanged(new Uri("https://solona.art/updates.json"), 100, default);
        Assert.Empty(http.Requests[1].Headers.IfNoneMatch);
        Assert.Equal("\"feed\"", Assert.Single(http.Requests[2].Headers.IfNoneMatch).Tag);
    }

    private sealed class CutStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => throw new IOException("the connection was closed");
    }

    [Fact] // [EDGE-hebe-core-14]
    public async Task ConnectionLostInTheBody_IsTheNetworksFault() => Assert.Equal(UpdateProblem.Network, await Problem(
        new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new CutStream()) })));

    [Fact] // [AC-sources-7] [EDGE-sources-17]
    public async Task OnlyTheSitesOwnHosts()
    {
        var http = new FakeHttp(r => r.RequestUri!.Host == "one.site" ? FakeHttp.Redirect("https://two.site/x") : FakeHttp.Bytes(Body));
        using var one = new HttpFetcher(["one.site"], http);
        var e = await Assert.ThrowsAsync<UpdateException>(() => one.Get(new Uri("https://one.site/x"), 100, default));
        Assert.Equal(UpdateProblem.UnsafeAddress, e.Problem);
        Assert.Single(http.Requests);
        using var both = new HttpFetcher(["one.site", "two.site"], http);
        Assert.Equal(Body, await both.Get(new Uri("https://one.site/x"), 100, default));
    }
}

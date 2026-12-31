using Hebe.Core;
using Hebe.Settings;
using Hebe.Sources;
using Hebe.Tests.Support;
using Hebe.Updates;
using Xunit;

namespace Hebe.Tests;

public class UpdateSourcesTests
{
    private readonly FakeSite one = new("one.site") { Listed = true }, two = new("two.site") { Listed = true };
    private UpdateSources Both => new([one, two]);

    public UpdateSourcesTests() { one.Publish("lamp", new PackBuilder { Name = "Lamp" }); two.Publish("lamp", new PackBuilder { Name = "Lamp" }); }

    private static InstalledMod Lamp(string website = "") => new("Lamp", "Lamp", "Solona", "1.0", website);
    private static string Show(MatchResult m) => m switch
    {
        MatchResult.Found f => "found " + f.Offer.Key,
        MatchResult.Suggest s => "suggest " + string.Join(",", s.Offers.Select(o => o.Key)),
        _ => "none",
    };

    [Fact] // [AC-sources-4]
    public void LinkWins()
    {
        var answered = new ModRecord { Source = "one.site", ConfirmedKey = "one.site/lamp" };
        Assert.Equal("found two.site/lamp", Show(Both.Match(Lamp(two.LinkOf("lamp")), answered)));
        Assert.Equal("found one.site/lamp", Show(Both.Match(Lamp(), answered)));
        Assert.Equal("suggest one.site/lamp,two.site/lamp", Show(Both.Match(Lamp(), null)));
        Assert.Equal("suggest one.site/lamp,two.site/lamp", Show(Both.Match(Lamp("https://example.com/"), null)));
    }

    [Fact] // [EDGE-sources-10]
    public void LinkedButNotListed_NobodyElseAsked() => Assert.Equal("none", Show(Both.Match(Lamp(two.LinkOf("gone")), null)));

    [Fact] // [EDGE-sources-11]
    public void ConfirmedGone_AskedAgain() =>
        Assert.Equal("suggest one.site/lamp,two.site/lamp", Show(Both.Match(Lamp(), new() { Source = "two.site", ConfirmedKey = "two.site/gone" })));

    [Fact] // [EDGE-sources-11]
    public void ConfirmedSiteWithoutList_NothingChanges()
    {
        two.Listed = false;
        Assert.Equal("none", Show(Both.Match(Lamp(), new() { Source = "two.site", ConfirmedKey = "two.site/lamp" })));
    }

    [Fact] // [EDGE-sources-9]
    public void ConfirmedForASiteThatIsGone_AskedAgain() =>
        Assert.Equal("suggest one.site/lamp,two.site/lamp", Show(Both.Match(Lamp(), new() { Source = "gone.site", ConfirmedKey = "gone.site/lamp" })));

    [Fact] // [EDGE-sources-12]
    public void OneListMissing_OnlyTheOtherIsNamed()
    {
        one.Listed = false;
        Assert.Equal("suggest two.site/lamp", Show(Both.Match(Lamp(), null)));
        one.Listed = true;
        Assert.Equal("found two.site/lamp", Show(Both.Match(Lamp(), new() { Source = "two.site", ConfirmedKey = "two.site/lamp" })));
    }

    [Fact] // [EDGE-sources-13]
    public void Refused_AllSites()
    {
        Verdict Of(string website) => UpdateRules.Decide(new RuleInput(Lamp(website), Both.Match(Lamp(website), Refused), Refused, null, new Dictionary<string, UpdateMode>(), false, default)).Verdict;
        Assert.Equal(Verdict.LeftAlone, Of(""));
        Assert.Equal(Verdict.LeftAlone, Of(one.LinkOf("lamp")));
        Assert.NotEqual(Verdict.LeftAlone, Of(two.LinkOf("lamp")));   // the player gave it another site's link since
    }
    private static readonly ModRecord Refused = new() { Source = "one.site", Refused = true };

    [Theory] // [EDGE-sources-18]
    [InlineData("")]
    [InlineData("One.site")]
    [InlineData("one.site.")]
    [InlineData("../one")]
    [InlineData("one/site")]
    [InlineData("two.site")]
    public void BadOrRepeatedId_Throws(string id) => Assert.Throws<ArgumentException>(() => new UpdateSources([new FakeSite(id), two]));

    [Fact] // [EDGE-sources-21]
    public void TwoClaimACopy_FirstHasIt()
    {
        var sources = new UpdateSources([one, new FakeSite("a.site", "author"), new FakeSite("b.site", "AUTHOR")]);
        Assert.Equal("a.site", sources.ByHeliosphereAuthor("Author")!.Id);
        Assert.Null(sources.ByHeliosphereAuthor("someone"));
        Assert.Null(sources.ByHeliosphereAuthor(""));
    }
}

/// <summary>What every site must keep to, whoever writes it.</summary>
public class SourceContractTests
{
    private static async Task<(IUpdateSource Site, InstalledMod Linked, string Host)> Make(string which)
    {
        if (which == "fake")
        {
            var fake = new FakeSite().Publish("iris", new PackBuilder { Name = "Iris" }, picture: true);
            await fake.Refresh(default);
            return (fake, new InstalledMod("m", "Iris", "Solona", "1.0", fake.LinkOf("iris")), "other.site");
        }
        var mod = FeedTests.Mod("iris");
        mod["picture"] = PictureTests.Json();
        var solona = new SolonaArtSource(new FakeHttp(_ => FakeHttp.Bytes(System.Text.Encoding.UTF8.GetBytes(FeedTests.Feed(mod).ToJsonString()))));
        await solona.Refresh(default);
        return (solona, new InstalledMod("m", "Iris", "Solona", "1.0", "https://solona.art/mods/iris/"), "solona.art");
    }

    [Theory] // [AC-sources-3] [AC-sources-7] [EDGE-sources-46]
    [InlineData("solona.art")]
    [InlineData("fake")]
    public async Task Site_KeepsToTheContract(string which)
    {
        var (site, linked, host) = await Make(which);
        Assert.True(SourceId.IsValid(site.Id));
        Assert.True(site.HasList && site.Recognises(linked.Website) && !site.Recognises("https://example.com/") && !site.Recognises(null));
        var offer = Assert.IsType<MatchResult.Found>(site.Match(linked, null)).Offer;
        Assert.Equal(site.Id, offer.Source);
        Assert.Equal(which == "fake", offer.Key.StartsWith(site.Id + "/"));
        Assert.Equal((site.Id, "iris"), (offer.Picture!.Source, offer.Picture.Slug));
        foreach (var address in new[] { offer.Page!, offer.Picture.Address }) Assert.True(HttpFetcher.IsSafe(new Uri(address), [host]), address);
        Assert.Equal(which == "fake" ? UpdateMode.NotifyOnly : UpdateMode.Automatic, site.DefaultMode);
        site.Dispose();
    }

    [Fact] // [AC-sources-3]
    public void WithoutAList_NothingMatches()
    {
        foreach (var site in new IUpdateSource[] { new SolonaArtSource(), new FakeSite() })
        {
            Assert.False(site.HasList);
            Assert.IsType<MatchResult.None>(site.Match(new InstalledMod("m", "Iris", "Solona", "1.0", "https://solona.art/mods/iris/"), "iris"));
        }
    }
}

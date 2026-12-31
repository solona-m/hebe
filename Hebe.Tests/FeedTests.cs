using System.Text;
using System.Text.Json.Nodes;
using Hebe.Core;
using Hebe.Sources;
using Xunit;

namespace Hebe.Tests;

public class FeedTests
{
    internal const string Sha1 = "1111111111111111111111111111111111111111111111111111111111111111";
    internal const string Sha2 = "2222222222222222222222222222222222222222222222222222222222222222";

    internal static JsonObject Mod(string slug, string name = "Iris", string packName = "Iris - by Solona", string author = "Solona",
                                   string version = "1.2.0", string sha = Sha1, bool auto = true, long size = 1000) => new()
    {
        ["slug"] = slug, ["name"] = name, ["packName"] = packName, ["author"] = author, ["version"] = version, ["size"] = size,
        ["sha256"] = sha, ["auto"] = auto,
    };

    internal static JsonObject Feed(params JsonObject[] mods) => new()
    {
        ["schema"] = 1, ["download"] = "https://solona.art/dl/{slug}?update=1", ["mods"] = new JsonArray(mods),
        ["hidden"] = new JsonArray(new JsonObject
        {
            ["ids"] = new JsonArray("2261b35999e02838f096e435b6f48b29e411b1f7032051305b0810d2e59ba7b1",
                                    "3c4458495c237bbdad4f78320154e056fedef5b7bf8d534da9f7f455074ef850"),
            ["version"] = "2.0.0", ["size"] = 1000, ["sha256"] = Sha2, ["auto"] = true,
        }),
        ["renames"] = new JsonObject { ["doublevest"] = "sawyer" },
    };

    internal static SolonaFeed Parse(JsonNode feed) => SolonaFeed.Parse(Encoding.UTF8.GetBytes(feed.ToJsonString()));

    internal static InstalledMod Installed(string website, string name = "Iris - by Solona", string author = "Solona", string version = "1.0.0") =>
        new("Iris - by Solona", name, author, version, website);

    private static MatchResult Copy(string name, string author, params JsonObject[] mods) =>
        Parse(Feed(mods)).MatchCopy(Installed("https://heliosphere.app/mod/abcd", "[HS] " + name, author) with { Heliosphere = new("solona.art", "id", name, "1.0.0", "sha") }) is { } own
            ? new MatchResult.Found(own) : new MatchResult.None();

    [Fact] // [AC-helio-redirect-1]
    public void Copy_MatchesByName()
    {
        foreach (var name in new[] { "Iris", "Iris - by Solona" })
        {
            var offer = Assert.IsType<MatchResult.Found>(Copy(name, "Solona", Mod("iris"), Mod("rose", "Rose", "Rose - by Solona"))).Offer;
            Assert.Equal(("iris", "iris", false), (offer.Key, offer.DownloadSlug, offer.AskBeforeMove));
        }
        Assert.IsType<MatchResult.Found>(Copy("In the pack", "Solona", Mod("iris", packName: "In the pack")));
    }

    [Fact] // [EDGE-helio-redirect-3]
    public void Copy_NoneTwinOrNoAuto_NoMatch()
    {
        Assert.IsType<MatchResult.None>(Copy("Rose", "Solona", Mod("iris")));
        Assert.IsType<MatchResult.None>(Copy("iris", "Solona", Mod("iris")));
        Assert.IsType<MatchResult.None>(Copy("Iris", "Solona", Mod("iris"), Mod("iris-2")));
        Assert.IsType<MatchResult.None>(Copy("Iris", "Solona", Mod("iris"), Mod("iris-2", packName: "", author: "", version: "", auto: false)));
        Assert.IsType<MatchResult.None>(Copy("Iris", "Solona", Mod("iris", packName: "", author: "", version: "", auto: false)));
    }

    [Fact] // [EDGE-helio-redirect-2]
    public void Copy_OtherAuthor_NoMatch() => Assert.IsType<MatchResult.None>(Copy("Iris", "Somebody Else", Mod("iris")));

    [Theory] // [EDGE-helio-redirect-29]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("null", true)]
    [InlineData("\"no\"", true)]
    [InlineData("0", true)]
    public void AskBeforeMove_AnythingButFalseAsks(string value, bool asks)
    {
        var mod = Mod("iris");
        mod["askBeforeMove"] = JsonNode.Parse(value);
        Assert.Equal(asks, ((MatchResult.Found)Copy("Iris", "Solona", mod)).Offer.AskBeforeMove);
    }

    [Fact] // [EDGE-hebe-core-1]
    public void UnknownSchema_ChangesNothing_SaysUpdatePlugin()
    {
        var feed = Feed(Mod("iris"));
        feed["schema"] = 2;
        Assert.Throws<NewerSchemaException>(() => Parse(feed));
    }

    [Theory] // [EDGE-hebe-core-2]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"schema":1,"download":"https://evil.example/{slug}","mods":[],"hidden":[],"renames":{}}""")]
    [InlineData("""{"schema":1,"download":"http://solona.art/dl/{slug}","mods":[],"hidden":[],"renames":{}}""")]
    [InlineData("""{"schema":1,"download":"https://solona.art/dl/x","mods":[],"hidden":[],"renames":{}}""")]
    public void BadFeed_IsRefusedWhole(string text) =>
        Assert.Throws<InvalidDataException>(() => SolonaFeed.Parse(Encoding.UTF8.GetBytes(text)));

    [Fact] // [AC-hebe-previews-9] first run against the reader that knew no pictures
    public void UnknownFields_AreIgnored()
    {
        var mod = Mod("iris");
        mod["picture"] = new JsonObject { ["src"] = "img/iris/0-480.jpg?v=7773b117", ["width"] = 480, ["height"] = 270, ["nsfw"] = false };
        mod["later"] = new JsonObject { ["list"] = new JsonArray(1, "two", new JsonObject()), ["size"] = "none" };
        var feed = Feed(mod);
        feed["later"] = new JsonArray(new JsonObject { ["slug"] = 5 });
        var found = Assert.IsType<MatchResult.Found>(Parse(feed).Match(Installed("https://solona.art/mods/iris/"), null));
        Assert.Equal(("iris", "1.2.0", Sha1, 1000L), (found.Offer.Key, found.Offer.Version, found.Offer.Sha256, found.Offer.Size));
    }

    [Fact] // [EDGE-hebe-core-3]
    public void BadEntry_IsSkippedAlone()
    {
        var wrongType = Mod("typed"); wrongType["size"] = "big";
        var feed = Parse(Feed(Mod("iris"), Mod("Bad Slug"), Mod("no-size", size: 0), Mod("bad-sha", sha: "xyz"), Mod("long", name: new string('a', 201)),
                              Mod("ver", version: new string('1', 33)), wrongType, Mod("sawyer")));
        Assert.Equal(["iris", "sawyer"], feed.Slugs.Order());
    }

    [Theory] // [EDGE-hebe-core-4]
    [InlineData("https://solona.art/mods/iris/", "iris")]
    [InlineData("http://www.solona.art/mods/iris", "iris")]
    [InlineData("HTTPS://Solona.Art/mods/IRIS/", "iris")]
    [InlineData("https://solona.art/mods/doublevest/", "sawyer")]
    public void WebsiteForms_AndRenames_Match(string website, string key)
    {
        var match = Parse(Feed(Mod("iris"), Mod("sawyer"))).Match(Installed(website), null);
        Assert.Equal(key, Assert.IsType<MatchResult.Found>(match).Offer.Key);
    }

    [Theory]
    [InlineData("https://solona.art/mods/other/")]
    [InlineData("https://solona.art.evil.example/mods/iris/")]
    [InlineData("https://solona.art/mods/iris/x")]
    [InlineData("https://solona.art/mods/iris/\n")]
    public void OtherAddresses_DoNotMatch(string website) =>
        Assert.IsNotType<MatchResult.Found>(Parse(Feed(Mod("iris"))).Match(Installed(website, name: "Something else"), null));

    [Theory] // [EDGE-hebe-core-5]
    [InlineData("example-mod")]
    [InlineData("example-mod-old")]
    public void HiddenId_MatchesContractVectors_ShowsInstalledName(string slug)
    {
        var offer = Assert.IsType<MatchResult.Found>(Parse(Feed(Mod("iris"))).Match(Installed($"https://solona.art/mods/{slug}/", "My Secret"), null)).Offer;
        Assert.Equal("My Secret", offer.DisplayName);
        Assert.Equal("2.0.0", offer.Version);
        Assert.DoesNotContain(slug, offer.Key);
        Assert.Equal("", offer.Author);   // [AC-hebe-core-10] rule 3: a hidden entry never asks about the author
    }

    [Fact] // [AC-hebe-core-7]
    public void DownloadSlug_InstalledForListedRenamedHidden_EntrysForConfirmed()
    {
        var feed = Parse(Feed(Mod("iris"), Mod("sawyer")));
        string Slug(string site, string? confirmed = null) => Assert.IsType<MatchResult.Found>(feed.Match(Installed(site), confirmed)).Offer.DownloadSlug;
        Assert.Equal("iris", Slug("https://solona.art/mods/iris/"));
        Assert.Equal("doublevest", Slug("https://solona.art/mods/doublevest/"));
        Assert.Equal("example-mod-old", Slug("https://solona.art/mods/example-mod-old/"));
        Assert.Equal("sawyer", Slug("", "sawyer"));
        Assert.Equal("https://solona.art/dl/doublevest?update=1", feed.Address("doublevest").AbsoluteUri);
    }

    [Fact] // [EDGE-hebe-core-10]
    public void SharedName_PlayerChooses_EmptyNameNeverMatches()
    {
        var feed = Parse(Feed(Mod("one"), Mod("two"), Mod("zip", packName: "", author: "", version: "", auto: false)));
        Assert.Equal(["one", "two"], Assert.IsType<MatchResult.Suggest>(feed.Match(Installed(""), null)).Offers.Select(o => o.Key).Order());
        Assert.IsType<MatchResult.None>(feed.Match(Installed("", name: "", author: ""), null));
        Assert.IsType<MatchResult.None>(feed.Match(Installed("", author: "Someone"), null));
    }

    [Fact] // [AC-hebe-core-10] rule 4
    public void EmptyAuthor_MatchesPackNameAlone_StillAsks() =>
        Assert.IsType<MatchResult.Suggest>(Parse(Feed(Mod("iris"))).Match(Installed("", author: ""), null));

    [Fact] // [EDGE-hebe-core-45]
    public void Text_CleanedByRune_CountedInCodePoints()
    {
        Assert.Equal("Iris😀", FeedText.Clean(" \u200BIr\u0007is😀\uD83D\u2028 "));
        var emoji = string.Concat(Enumerable.Repeat("😀", 200));
        Assert.Contains("iris", Parse(Feed(Mod("iris", name: emoji))).Slugs);
        Assert.DoesNotContain("iris", Parse(Feed(Mod("iris", name: emoji + "a"))).Slugs);
        Assert.IsType<MatchResult.Suggest>(Parse(Feed(Mod("iris", packName: "Iris😀"))).Match(Installed("", name: "Iris\u200B😀 "), null));
    }

    [Fact]
    public void TheLiveFeedsShape_ParsesWhole()
    {
        var feed = Parse(Feed(Mod("iris"), Mod("bundle", packName: "", author: "", version: "", auto: false)));
        Assert.Equal(2, feed.Slugs.Count());
        Assert.False(Assert.IsType<MatchResult.Found>(feed.Match(Installed("https://solona.art/mods/bundle/"), null)).Offer.Auto);
    }

    [Fact]
    public void MatchingTime_DoesNotGrowWithTheFeed()
    {
        var library = Enumerable.Range(0, 2000).Select(i => new InstalledMod($"f{i}", $"M {i % 100} - by Solona", "Solona", "1", "")).ToList();
        SolonaFeed Of(int count)
        {
            var mods = new JsonArray();
            for (int i = 0; i < count; i++)
            {
                var mod = Mod($"m-{i}", $"M {i}", $"M {i} - by Solona");
                mod["picture"] = PictureTests.Json($"img/m-{i}/0-480.jpg?v=0123abcd");
                mods.Add(mod);
            }
            var root = new JsonObject { ["schema"] = 1, ["download"] = "https://solona.art/dl/{slug}?update=1", ["mods"] = mods, ["hidden"] = new JsonArray(), ["renames"] = new JsonObject() };
            return SolonaFeed.Parse(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString()));
        }
        double Best(SolonaFeed feed) => Enumerable.Range(0, 10).Min(_ =>
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            Assert.All(library, m => Assert.IsType<MatchResult.Suggest>(feed.Match(m, null)));
            return time.Elapsed.TotalMilliseconds;
        });
        SolonaFeed small = Of(100), large = Of(5000);
        Best(small);   // warm
        Assert.InRange(Best(large), 0, Best(small) * 8);   // a search would take about 50 times as long
    }
}

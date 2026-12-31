using Hebe.Core;
using Hebe.Updates;
using Xunit;

namespace Hebe.Tests;

public class RuleTests
{
    private static Offer Offer(string version = "1.2.0", string sha = FeedTests.Sha1, bool auto = true) =>
        new("solona.art", "iris", "iris", "Iris", "Solona", version, 1000, sha, auto, "https://solona.art/mods/iris/");

    [Theory] // [EDGE-hebe-core-6]
    [InlineData("1.1", "1.1.0", 0)]
    [InlineData("1.1.", "1.1", 0)]
    [InlineData("1.10", "1.9", 1)]
    [InlineData("1", "1.0.0.1", -1)]
    [InlineData("99999999999999999999.1", "3", 1)]
    [InlineData("v1.1", "1.0", null)]
    [InlineData("", "1.0", null)]
    [InlineData("1..2", "1.0", null)]
    [InlineData("١.٢", "1.0", null)]
    public void VersionText_Compare(string a, string b, int? expected) => Assert.Equal(expected, VersionText.Compare(a, b));

    [Fact] // [EDGE-hebe-core-7]
    public void FirstSight_SameVersion_StoresBaseline() =>
        Assert.False(UpdateRules.IsNewer("1.2.0", Offer(), baselineSha: null, installedSha: null));

    [Fact]
    public void FirstSight_HigherVersion_Updates() => Assert.True(UpdateRules.IsNewer("1.1.9", Offer(), null, null));

    [Fact]
    public void SameVersion_ChangedHash_Updates() => Assert.True(UpdateRules.IsNewer("1.2.0", Offer(), FeedTests.Sha2, null));

    [Fact] // [EDGE-hebe-core-8]
    public void NeverDowngrades()
    {
        Assert.False(UpdateRules.IsNewer("2.0", Offer(), null, null));
        Assert.False(UpdateRules.IsNewer("2.0", Offer(), FeedTests.Sha2, null));
    }

    [Fact] // [EDGE-hebe-core-6]
    public void UnreadableVersion_ComparesHashesOnly()
    {
        Assert.False(UpdateRules.IsNewer("beta", Offer(), null, null));
        Assert.True(UpdateRules.IsNewer("beta", Offer(), FeedTests.Sha2, null));
        Assert.False(UpdateRules.IsNewer("beta", Offer(), FeedTests.Sha1, null));
    }

    [Fact] // [EDGE-hebe-core-9]
    public void SamePackIsNotInstalledTwice() => Assert.False(UpdateRules.IsNewer("1.0.0", Offer(), FeedTests.Sha1, installedSha: FeedTests.Sha1));

    [Theory] // [EDGE-helio-redirect-4]
    [InlineData("1.2.0", "1.2.0", true)]
    [InlineData("1.1", "1.0", true)]
    [InlineData("1.3", "1.0", false)]
    [InlineData("1.0", "1.3", false)]
    [InlineData("beta", "1.0", false)]
    [InlineData("1.0", "", false)]
    public void CanMove_BothVersions(string marker, string meta, bool expected)
    {
        var mod = new InstalledMod("f", "n", "Solona", meta, "");
        Assert.Equal(expected, UpdateRules.CanMove(mod with { Heliosphere = new("solona.art", "id", "n", marker, "sha") }, Offer()));
        Assert.False(UpdateRules.CanMove(mod, Offer()));
    }

    [Theory] // [AC-hebe-core-10]
    [InlineData("solona ", false)]
    [InlineData("", false)]
    [InlineData("Someone", true)]
    public void OtherAuthor_IsAsked(string installed, bool ask) => Assert.Equal(ask, UpdateRules.AsksAuthor(installed, Offer()));

    [Fact] // [AC-hebe-core-10]
    public void HiddenEntry_NeverAsksAboutAuthor() => Assert.False(UpdateRules.AsksAuthor("Someone", Offer() with { Author = "" }));

    [Fact] // [AC-hebe-core-1] [AC-hebe-core-2]
    public void ModsChoice_ThenTheSites()
    {
        UpdateMode Mode(UpdateMode? mod, UpdateMode site)
        {
            var one = new InstalledMod("m", "Iris", "Solona", "1", "");
            return UpdateRules.Decide(new RuleInput(one, new MatchResult.Found(Offer()), new() { Choice = mod }, null, new Dictionary<string, UpdateMode> { ["solona.art"] = site }, false, default)).Mode;
        }
        Assert.Equal(UpdateMode.Automatic, Mode(null, UpdateMode.Automatic));
        Assert.Equal(UpdateMode.NotifyOnly, Mode(null, UpdateMode.NotifyOnly));
        Assert.Equal(UpdateMode.Never, Mode(UpdateMode.Never, UpdateMode.Automatic));
        Assert.Equal(UpdateMode.Automatic, Mode(UpdateMode.Automatic, UpdateMode.NotifyOnly));
    }
}

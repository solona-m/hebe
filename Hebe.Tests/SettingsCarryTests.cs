using System.Text.Json;
using Hebe.Core;
using Hebe.Updates;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

public class SettingsCarryTests
{
    private static Dictionary<string, List<string>> Map(params (string Group, string[] Options)[] g) => g.ToDictionary(x => x.Group, x => x.Options.ToList());

    private static Dictionary<string, List<string>> Plan(PackBuilder pack, Dictionary<string, List<string>> before, Dictionary<string, List<string>>? now = null) =>
        SettingsCarry.Plan(before, ModGroups.Read(pack.Meta()), now ?? []).ToDictionary(w => w.Group, w => w.Options.ToList());

    [Fact] // [EDGE-hebe-core-25]
    public void Carry_InsertedMovedRemovedRenamed()
    {
        var pack = new PackBuilder().Group("New first", "Single", 1, "A", "B").Group("Size", "Single", 0, "Tiny", "Small", "Large")
                                    .Group("Parts", "Multi", 1, "Extra", "Bow", "Belt").Group("Colour", "Single", 1, "Red", "Blue");
        var writes = Plan(pack, Map(("Size", ["Large"]), ("Parts", ["Belt", "Gone"]), ("Colour", ["Removed"]), ("Old group", ["X"])));
        Assert.Equal(["B"], writes["New first"]);
        Assert.Equal(["Large"], writes["Size"]);
        Assert.Equal(["Belt"], writes["Parts"]);    // the new option "Extra" stays off
        Assert.Equal(["Blue"], writes["Colour"]);   // nothing survived: the default
        Assert.DoesNotContain("Old group", writes.Keys);
    }

    [Fact]
    public void Carry_NothingTicked_StaysSo() =>
        Assert.Equal([], Plan(new PackBuilder().Group("Parts", "Multi", 1, "Bow", "Belt"), Map(("Parts", [])), Map(("Parts", ["Bow"])))["Parts"]);

    [Fact]
    public void Carry_WritesOnlyDifferences() =>
        Assert.Empty(Plan(new PackBuilder().Group("Parts", "Multi", 0, "Bow", "Belt"), Map(("Parts", ["Belt", "Bow"])), Map(("Parts", ["Bow", "Belt"]))));

    [Theory] // [EDGE-hebe-core-26]
    [InlineData("Imc")]
    [InlineData("Combining")]
    public void Carry_ImcAndCombining_AreBitmasks(string type)
    {
        var pack = new PackBuilder().Group("Show", type, 5, "A", "B", "C");
        Assert.Equal(["A", "C"], Plan(pack, [])["Show"]);
        Assert.Equal(["A", "B"], Plan(pack, Map(("Show", ["B", "A"])))["Show"]);
    }

    [Fact] // [EDGE-helio-redirect-28] [EDGE-helio-redirect-14]
    public void Lost_AgreesWithPlan()
    {
        var pack = new PackBuilder().Group("Size", "Single", 0, "Small", "Large").Group("Parts", "Multi", 1, "Bow", "Belt").Group("Now one", "Single", 1, "A", "B").Group("Empty", "Single", 0);
        List<LostChoice> Lost(params (string, string[])[] before) => SettingsCarry.Lost(Map(before), ModGroups.Read(pack.Meta()));
        Assert.Empty(Lost(("Size", ["Large"]), ("Parts", ["Bow", "Belt"]), ("Now one", ["A"])));
        Assert.Empty(Lost(("Parts", [])));                                                  // nothing ticked stays so
        Assert.Equal([new("Size", "Huge")], Lost(("Size", ["Huge"])));
        Assert.Equal([new("Parts", "Hat")], Lost(("Parts", ["Bow", "Hat"])));
        Assert.Equal([new("Gone", "X")], Lost(("Gone", ["X"])));
        Assert.Empty(Lost(("Gone", [])));                                                   // nothing was in effect
        Assert.Equal([new("Now one", "B")], Lost(("Now one", ["A", "B"])));                 // one of the two ticks
        Assert.Equal([new("Now one", null)], Lost(("Now one", [])));                        // the default comes on
        Assert.Equal(["B"], Plan(pack, Map(("Now one", [])))["Now one"]);
        Assert.Equal([new("Empty", "X")], Lost(("Empty", ["X"])));
        Assert.Equal([new("Size", "large")], Lost(("Size", ["large"])));                    // Penumbra's names are exact
    }

    [Fact] // [EDGE-helio-redirect-22] [EDGE-helio-redirect-27]
    public void Groups_OfAFormat3Pack()
    {
        using var t = new TempFolder();
        new PackBuilder().Group("Size", "Single", 1, "Small", "Large").Group("Parts", "Multi", 0, "Bow").Format3().Folder(t["old"]);
        Assert.Equal(["Size", "Parts"], ModGroups.OfPack(t["old"])!.Select(g => g.Name));
        Assert.Equal(["Large"], ModGroups.OfPack(t["old"])![0].Defaults);
        File.WriteAllText(Path.Combine(t["old"], "group_003_x.json"), "{");
        Assert.Null(ModGroups.OfPack(t["old"]));
        File.WriteAllText(Path.Combine(t["old"], "group_003_x.json"), "{}");
        Assert.Null(ModGroups.OfPack(t["old"]));
        new PackBuilder().Group("Size", "Single", 0, "Small").Folder(t["new"]);
        Assert.Equal(["Size"], ModGroups.OfPack(t["new"])!.Select(g => g.Name));
        Assert.Null(ModGroups.OfPack(t["missing"]));
    }

    [Fact]
    public void Groups_OddMeta_DoesNotThrow()
    {
        Assert.Empty(ModGroups.Read("""{"Groups":[1,{"Name":5},null]}"""));
        Assert.Empty(ModGroups.Read("{}"));
        Assert.ThrowsAny<JsonException>(() => ModGroups.Read("{"));
    }
}

using System.Text.Json;
using Hebe.Tests.Support;
using Hebe.Updates;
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

    [Fact]
    public void Groups_OddMeta_DoesNotThrow()
    {
        Assert.Empty(ModGroups.Read("""{"Groups":[1,{"Name":5},null]}"""));
        Assert.Empty(ModGroups.Read("{}"));
        Assert.ThrowsAny<JsonException>(() => ModGroups.Read("{"));
    }
}

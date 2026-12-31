using System.Buffers.Binary;
using System.Text;
using Hebe.Core;
using Hebe.Updates;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

public class PackUnpackerTests
{
    private static readonly byte[] Meta = Encoding.UTF8.GetBytes(new PackBuilder().Meta());

    private static UpdateProblem? Run(byte[] zip, PackUnpacker? unpacker = null, Action<string>? check = null)
    {
        using var t = new TempFolder();
        File.WriteAllBytes(t["pack.pmp"], zip);
        try
        {
            (unpacker ?? new PackUnpacker(_ => long.MaxValue, _ => true)).Unpack(t["pack.pmp"], t["out"], default);
            check?.Invoke(t["out"]);
            return null;
        }
        catch (UpdateException e) { return e.Problem; }
        finally { Assert.Equal([t["pack.pmp"]], Directory.GetFiles(t.Path)); }   // nothing written beside the target
    }

    [Fact]
    public void GoodPack_IsUnpackedWhole() => Assert.Null(Run(new PackBuilder().File("a/b.tex", "x").File(@"c\d.mdl", "y").Zip(), check: o =>
    {
        Assert.Equal("x", File.ReadAllText(Path.Combine(o, "a", "b.tex")));
        Assert.Equal("y", File.ReadAllText(Path.Combine(o, "c", "d.mdl")));
        Assert.True(File.Exists(Path.Combine(o, "meta.json")));
    }));

    [Theory] // [EDGE-hebe-core-15]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData(@"..\evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("C:evil.txt")]
    [InlineData("file.txt:stream")]
    [InlineData("con.txt")]
    [InlineData("a/NUL")]
    [InlineData("a./b")]
    [InlineData("a /b")]
    [InlineData("a//b")]
    [InlineData("META.json")]
    public void UnsafeNames_Refused(string name) =>
        Assert.Equal(UpdateProblem.UnsafePack, Run(PackBuilder.Raw(("meta.json", Meta), (name, [1]))));

    [Fact] // [EDGE-hebe-core-16]
    public void Bomb_StopsAtCap_EvenWithFalseHeaders()
    {
        var zip = PackBuilder.Raw(("meta.json", Meta), ("big", new byte[200_000]));
        Assert.Equal(UpdateProblem.UnsafePack, Run(zip, new PackUnpacker(_ => long.MaxValue, _ => true) { MaxBytes = 100_000 }));
        // the directory lies: it says "big" unpacks to 10 bytes
        for (int i = 0; i + 46 < zip.Length; i++)
            if (BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(i)) == 0x02014b50 && BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(i + 24)) == 200_000)
                BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(i + 24), 10);
        long written = 0;
        var lied = Run(zip, new PackUnpacker(_ => long.MaxValue, _ => true) { MaxBytes = 100_000 }, o => written = new FileInfo(Path.Combine(o, "big")).Length);
        Assert.Equal((UpdateProblem.BadPack, 0L), (lied, written));
        Assert.Equal(UpdateProblem.UnsafePack, Run(PackBuilder.Raw(("meta.json", Meta), ("a", []), ("b", [])), new PackUnpacker(_ => long.MaxValue, _ => true) { MaxEntries = 2 }));
    }

    [Fact] // [EDGE-hebe-core-17]
    public void NoSpace_SaidBeforeUnpacking()
    {
        using var t = new TempFolder();
        File.WriteAllBytes(t["p"], new PackBuilder().Zip());
        Assert.Equal(UpdateProblem.NoSpace, Assert.Throws<UpdateException>(() => new PackUnpacker(_ => 10, _ => true).Unpack(t["p"], t["out"], default)).Problem);
        Assert.False(Directory.Exists(t["out"]));
    }

    [Fact] // [EDGE-hebe-core-18]
    public void NoRootMeta_Refused()
    {
        Assert.Equal(UpdateProblem.BadPack, Run(PackBuilder.Raw(("sub/meta.json", Meta))));
        Assert.Equal(UpdateProblem.BadPack, Run(PackBuilder.Raw(("meta.json", "{"u8.ToArray()))));
        Assert.Equal(UpdateProblem.BadPack, Run(new PackBuilder { Name = "" }.Zip()));
        Assert.Equal(UpdateProblem.BadPack, Run([1, 2, 3]));
    }

    [Fact] // [EDGE-hebe-core-41]
    public void NewerFormatOrFeature_RefusedBeforeSwap()
    {
        Assert.Equal(UpdateProblem.NeedsNewerPenumbra, Run(new PackBuilder { FileVersion = 5 }.Zip()));
        var odd = new PackBuilder { RequiredFeatures = ["Atch", "Future"] }.Zip();
        Assert.Equal(UpdateProblem.NeedsNewerPenumbra, Run(odd, new PackUnpacker(_ => long.MaxValue, f => !f.Contains("Future"))));
        Assert.Null(Run(new PackBuilder { FileVersion = 3 }.Zip()));   // [EDGE-hebe-core-19] older: Penumbra converts it
    }

    [Fact] // [EDGE-hebe-core-49]
    public void PackWithHeliosphereFile_Refused() =>
        Assert.Equal(UpdateProblem.UnsafePack, Run(new PackBuilder().File("Heliosphere.json", "{}").Zip()));

    [Fact] // [EDGE-hebe-core-20]
    public void V5Model_IsNotRefused() =>
        Assert.Null(Run(PackBuilder.Raw(("meta.json", Meta), ("a.mdl", [5, 0, 0, 1, 0, 0, 0, 0]))));
}

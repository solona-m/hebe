namespace Hebe.TestHarness;

internal static class QaPicture
{
    public const int Width = 320, Height = 180;
    /// <summary>A plain test picture.</summary>
    public static readonly byte[] Jpeg = Convert.FromBase64String(
        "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" +
        "x6L/AL4/kadHpcEciuHkypBGSP8ACm61/wAei/74/kazc1OpGxai4xdzGooorqMAooooAckskefLkZM9dpxmn/arj/nvL/32aiopWQ7sl+1XH/PeX/vs0farj/nvL/32aioo5V2C7JftVx/z3l/77NH2q4/57y/99moqKOVdguyX7Vcf895f" +
        "++zR9quP+e8v/fZqKijlXYLsl+1XH/PeX/vs0farj/nvL/32aioo5V2C7JftVx/z3l/77NH2q4/57y/99moqKOVdguyX7Vcf895f++zR9quP+e8v/fZqKijlXYLsl+1XH/PeX/vs0farj/nvL/32aioo5V2C7JftVx/z3l/77NH2q4/57y/9" +
        "9moqKOVdguyX7Vcf895f++zR9quP+e8v/fZqKijlXYLsl+1XH/PeX/vs0farj/nvL/32aioo5V2C7JftVx/z3l/77NH2q4/57y/99moqKOVdguyX7Vcf895f++zR9quP+e8v/fZqKijlXYLsl+1XH/PeX/vs0farj/nvL/32aioo5V2C7Jft" +
        "Vx/z3l/77NH2q4/57y/99moqKOVdguyX7Vcf895f++zR9quP+e8v/fZqKijlXYLsl+1XH/PeX/vs0farj/nvL/32aioo5V2C7JftVx/z3l/77NNeaWQYeR2HXDMTTKKLILsKKKKYgooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAC" +
        "iiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKACiiigAooooAKKKKAP/9k=");
}

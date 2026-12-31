using System.Text.RegularExpressions;

namespace Hebe.Sources;

/// <summary>A mod's picture on solona.art. A changed picture has a new address; the NSFW flag can change under the same one.</summary>
public sealed partial record Picture
{
    public const int MaxBytes = 256 * 1024, MaxSide = 1024;

    [GeneratedRegex(@"^img/([a-z0-9-]{1,100})/[0-9]{1,2}-[0-9]{1,4}\.jpg\?v=([0-9a-f]{8})\z")] private static partial Regex Address();

    public string Src { get; }
    public string Slug { get; }
    public int Width { get; }
    public int Height { get; }
    public bool Nsfw { get; init; }
    private readonly string version;

    private Picture(string src, string slug, string version, int width, int height, bool nsfw) =>
        (Src, Slug, this.version, Width, Height, Nsfw) = (src, slug, version, width, height, nsfw);

    /// <summary>Null unless it is this mod's own picture and everything about it is as the feed's contract says.</summary>
    public static Picture? Of(string slug, string src, int width, int height, bool nsfw) =>
        Address().Match(src) is { Success: true } m && m.Groups[1].Value == slug && Fits(width, height)
            ? new Picture(src, slug, m.Groups[2].Value, width, height, nsfw) : null;

    public static bool Fits(int width, int height) => width is > 0 and <= MaxSide && height is > 0 and <= MaxSide;

    public Uri Uri => new("https://solona.art/" + Src);
    /// <summary>Made of checked characters only.</summary>
    public string FileName => $"{Slug}.{version}.jpg";
}

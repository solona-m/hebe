using System.Text.RegularExpressions;

namespace Hebe.Core;

/// <summary>A mod's picture on its site. A changed picture has a new version.</summary>
public sealed partial record Picture
{
    public const int MaxBytes = 256 * 1024, MaxSide = 1024;

    [GeneratedRegex(@"^[a-z0-9-]{1,100}\z")] private static partial Regex SlugShape();
    [GeneratedRegex(@"^[0-9a-f]{1,64}\z")] private static partial Regex VersionShape();

    public string Source { get; }
    public string Slug { get; }
    public string Version { get; }
    public string Address { get; }
    public int Width { get; }
    public int Height { get; }

    private Picture(string source, string slug, string version, string address, int width, int height) =>
        (Source, Slug, Version, Address, Width, Height) = (source, slug, version, address, width, height);

    /// <summary>Null when anything about it is odd: the source, slug and version become a path.</summary>
    public static Picture? Of(string source, string slug, string version, string address, int width, int height) =>
        SourceId.IsValid(source) && SlugShape().IsMatch(slug) && VersionShape().IsMatch(version) && Fits(width, height) ? new Picture(source, slug, version, address, width, height) : null;

    public static bool Fits(int width, int height) => width is > 0 and <= MaxSide && height is > 0 and <= MaxSide;

    public string FileName => $"{Slug}.{Version}.jpg";
}

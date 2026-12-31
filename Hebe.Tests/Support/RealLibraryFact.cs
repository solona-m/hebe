using Xunit;

namespace Hebe.Tests.Support;

/// <summary>
/// Runs only when HEBE_REAL_LIBRARY names a folder with copies of a player's hebe.json and the site's updates.json, and a
/// library.txt whose one line is the path of Penumbra's mod folder. It is only read.
/// </summary>
public sealed class RealLibraryFactAttribute : FactAttribute
{
    public static string? Folder => Environment.GetEnvironmentVariable("HEBE_REAL_LIBRARY");
    public RealLibraryFactAttribute() { if (string.IsNullOrEmpty(Folder)) Skip = "HEBE_REAL_LIBRARY isn't set"; }
}

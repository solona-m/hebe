using Xunit;

namespace Hebe.Tests.Support;

/// <summary>Runs only when HEBE_REAL_LIBRARY names a folder with copies of hebe.json and updates.json, and library.txt with the mod folder's path. Only reads.</summary>
public sealed class RealLibraryFactAttribute : FactAttribute
{
    public static string? Folder => Environment.GetEnvironmentVariable("HEBE_REAL_LIBRARY");
    public RealLibraryFactAttribute() { if (string.IsNullOrEmpty(Folder)) Skip = "HEBE_REAL_LIBRARY isn't set"; }
}

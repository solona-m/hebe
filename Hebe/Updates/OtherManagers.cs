namespace Hebe.Updates;

/// <summary>
/// Mods that Heliosphere keeps are Heliosphere's: Hebe never updates, suggests or draws on them. Its marker file counts
/// by itself, readable or not, since many of its folders lack the "hs-" prefix. A folder that can't be read counts too.
/// </summary>
public static class OtherManagers
{
    public const string HeliosphereFile = "heliosphere.json";

    public static bool IsManaged(string folder)
    {
        if (Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)).StartsWith("hs-", StringComparison.OrdinalIgnoreCase)) return true;
        return HasMarker(folder);
    }

    public static bool HasMarker(string folder)
    {
        try { return Directory.EnumerateFileSystemEntries(folder).Any(f => string.Equals(Path.GetFileName(f), HeliosphereFile, StringComparison.OrdinalIgnoreCase)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }
}

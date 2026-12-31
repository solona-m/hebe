using System.Text.RegularExpressions;
using Hebe.Core;

namespace Hebe.Updates;

/// <summary>Which names inside a pack may be written.</summary>
public static partial class PackPaths
{
    [GeneratedRegex(@"^(con|prn|aux|nul|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³])\s*(\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Device();

    /// <summary>Whether this is the plain name of a folder in root, by Windows' own reading: "..", "x\\y", "C:x" and "x." are not.</summary>
    public static bool IsFolderIn(string root, string name) =>
        name.Length > 0 && !name.Equals(Workspace.FolderName, StringComparison.OrdinalIgnoreCase) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && Path.GetFullPath(Path.Combine(root, name)) == Path.Combine(Path.GetFullPath(root), name);

    /// <summary>The path with backslashes, or null when it could leave the folder or mean something else to Windows.</summary>
    public static string? Safe(string name)
    {
        if (name.Length is 0 or > 400) return null;
        var parts = name.Replace('\\', '/').Split('/');
        foreach (var p in parts)
            if (p.Length == 0 || p is "." or ".." || p[^1] is '.' or ' ' || p[0] == ' ' || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Device().IsMatch(p)) return null;
        return string.Join('\\', parts);
    }

    /// <summary>The full path below <paramref name="root"/>; throws when it would end elsewhere.</summary>
    public static string Inside(string root, string name)
    {
        var full = Path.GetFullPath(root);
        var path = Safe(name) is { } safe ? Path.GetFullPath(Path.Combine(full, safe)) : null;
        return path != null && path.StartsWith(Path.TrimEndingDirectorySeparator(full) + "\\", StringComparison.OrdinalIgnoreCase)
            ? path : throw new UpdateException(UpdateProblem.UnsafePack, "unsafe name");
    }
}

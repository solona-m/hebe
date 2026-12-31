using System.Text.RegularExpressions;

namespace Hebe.Core;

/// <summary>A site's ID is also a folder name and the start of its keys.</summary>
public static partial class SourceId
{
    [GeneratedRegex(@"^[a-z0-9]([a-z0-9.-]{0,62}[a-z0-9-])?\z")] private static partial Regex Shape();

    public static bool IsValid(string? id) => id != null && Shape().IsMatch(id);
}

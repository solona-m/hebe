using System.Numerics;

namespace Hebe.Updates;

/// <summary>Versions as the feed's rule 6 wants them: dotted whole numbers, a missing part is 0, so 1.1 equals 1.1.0 (System.Version disagrees).</summary>
public static class VersionText
{
    /// <summary>-1, 0 or 1; null when either side isn't dotted whole numbers.</summary>
    public static int? Compare(string? a, string? b)
    {
        if (Parse(a) is not { } x || Parse(b) is not { } y) return null;
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int c = (i < x.Length ? x[i] : 0).CompareTo(i < y.Length ? y[i] : 0);
            if (c != 0) return Math.Sign(c);
        }
        return 0;
    }

    private static BigInteger[]? Parse(string? s)
    {
        s = s?.Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(s) || s.Length > 100) return null;
        var parts = s.Split('.');
        return parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit)) ? parts.Select(BigInteger.Parse).ToArray() : null;
    }
}

using System.Globalization;
using System.Text;

namespace Hebe.Sources;

/// <summary>
/// Cleans a name the way the feed's were: control, format and line-separator characters and lone surrogates out, then
/// the spaces at either end. By Rune, never by char, so an emoji's two halves stay together. Lengths are in code points.
/// </summary>
public static class FeedText
{
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (!text.AsSpan().ContainsAnyExceptInRange(' ', '~')) return text.Trim();   // plain ASCII, as nearly all names are
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length;)
        {
            if (!Rune.TryGetRuneAt(text, i, out var rune)) { i++; continue; }
            if (!IsHidden(rune)) sb.Append(rune.ToString());
            i += rune.Utf16SequenceLength;
        }
        return sb.ToString().Trim();
    }

    public static bool IsHidden(Rune r) => Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format
        or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate;

    public static int Length(string text) => text.EnumerateRunes().Count();
}

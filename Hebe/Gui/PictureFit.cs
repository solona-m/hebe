using System.Numerics;

namespace Hebe.Gui;

public static class PictureFit
{
    /// <summary>
    /// The size to draw a picture at, and the width to centre it in. Never bigger than the picture itself (at the
    /// player's scale). It must not depend on whether a scrollbar shows, or the picture's own size could make the
    /// scrollbar come and go every frame.
    /// </summary>
    public static (Vector2 Size, float Width) Fit(int width, int height, float available, float scrollbar, bool scrollbarShows, float scale, float line)
    {
        float room = Math.Max(1, scrollbarShows ? available : available - scrollbar);
        float by = Math.Min(scale, Math.Min(Math.Min(room, 480 * scale) / width, 18 * line / height));
        return (new Vector2(Math.Max(1, width * by), Math.Max(1, height * by)), room);
    }

    /// <summary>The purple of Hebe's jug. Opaque, so the words read the same on every picture and theme.</summary>
    public static readonly Vector4 TagBack = new(0.424f, 0.094f, 0.424f, 1), TagText = Vector4.One;

    /// <summary>
    /// Where "Update available" goes, from the picture's top left: flush in the top right corner. Null when it doesn't fit whole;
    /// the line on the page still says it.
    /// </summary>
    public static (Vector2 From, Vector2 To, Vector2 Text)? Tag(Vector2 picture, Vector2 text)
    {
        var pad = new Vector2(text.Y / 2, text.Y / 5);
        var size = text + pad * 2;
        if (size.X > picture.X || size.Y > picture.Y) return null;
        var from = new Vector2(picture.X - size.X, 0);
        return (from, from + size, from + pad);
    }
}

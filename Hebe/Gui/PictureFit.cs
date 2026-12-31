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
}

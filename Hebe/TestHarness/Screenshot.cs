using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;

namespace Hebe.TestHarness;

internal static class Screenshot
{
    private static readonly Guid Png = new("1b7cfaf4-713f-473c-bbcd-6137425faeaf");

    /// <summary>The game's main window with the plugins' windows in it, as PNG.</summary>
    public static async Task<byte[]> Take(ITextureProvider textures, ITextureReadbackProvider readback)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var window = new ImGuiViewportTextureArgs { ViewportId = ImGui.GetMainViewport().ID, TakeBeforeImGuiRender = false, KeepTransparency = false };
        using var wrap = await textures.CreateFromImGuiViewportAsync(window, "hebe-test-harness", limit.Token).ConfigureAwait(false);
        using var ms = new MemoryStream();
        await readback.SaveToStreamAsync(wrap, Png, ms, null, true, true, limit.Token).ConfigureAwait(false);
        return ms.ToArray();
    }
}

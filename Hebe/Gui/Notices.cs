using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
using Hebe.Penumbra;
using Hebe.Updates;

namespace Hebe.Gui;

/// <summary>Dalamud's notifications. A click opens the mod in Penumbra.</summary>
public sealed class Notices(INotificationManager manager, Guarded guard, Action<string> openMod) : INotices
{
    public void Updated(IReadOnlyList<(string Folder, string Name)> mods) =>
        Show(mods.Count == 1 ? "Mod updated" : $"{mods.Count} mods updated", NoticeText.Names(mods) + "\nYou'll see it after a redraw or a zone change.", NotificationType.Success, mods[0].Folder);

    public void Moved(string site, IReadOnlyList<(string Folder, string Name)> mods) =>
        Show(NoticeText.MovedTitle(site, mods.Count), NoticeText.Moved(mods), NotificationType.Success, mods[0].Folder);

    public void Available(IReadOnlyList<(string Folder, string Name)> mods) =>
        Show(mods.Count == 1 ? "Mod update available" : $"{mods.Count} mod updates available", NoticeText.Names(mods), NotificationType.Info, mods[0].Folder);

    public void Problem(string text, string? folder) => Show("Hebe", text, NotificationType.Warning, folder);

    private void Show(string title, string text, NotificationType type, string? folder) => guard.Run("notification", () =>
    {
        var n = manager.AddNotification(new Notification { Title = title, Content = text, Type = type, InitialDuration = TimeSpan.FromSeconds(10) });
        if (folder != null) n.Click += _ => guard.Run("notification", () => { openMod(folder); n.DismissNow(); });
    });
}

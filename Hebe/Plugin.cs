using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using Hebe.Gui;
using Hebe.Penumbra;
using Hebe.Settings;
using Hebe.Sources;
using Hebe.Updates;

namespace Hebe;

/// <summary>Puts the pieces together. Hebe has no window and no command: it shows itself inside Penumbra.</summary>
public sealed class Plugin : IDalamudPlugin
{
    [PluginService] private static IDalamudPluginInterface PluginInterface { get; set; } = null!;
    [PluginService] private static IPluginLog Log { get; set; } = null!;
    [PluginService] private static IFramework Framework { get; set; } = null!;
    [PluginService] private static IClientState ClientState { get; set; } = null!;
    [PluginService] private static ICondition Condition { get; set; } = null!;
    [PluginService] private static INotificationManager Notifications { get; set; } = null!;
    [PluginService] private static ITextureProvider Textures { get; set; } = null!;

    private readonly Guarded guard;
    private readonly UpdateSources sources = new([new SolonaArtSource()]);
    private readonly PenumbraIpc penumbra;
    private readonly Updater updater;
    private readonly Pictures pictures;
    private readonly PenumbraPanels panels;

    public Plugin()
    {
        guard = new Guarded((what, e) => Log.Error(e, $"Hebe: {what}"), () => DateTime.UtcNow);
        string folder = PluginInterface.GetPluginConfigDirectory();
        var store = new SettingsStore(Path.Combine(folder, "hebe.json"), sources.All.Select(s => s.Id), () => DateTime.UtcNow, m => Log.Warning(m));
        penumbra = new PenumbraIpc(PluginInterface, guard, m => Log.Warning(m), f => panels?.DrawMod(f), f => panels?.DrawPicture(f), () => panels?.DrawSettings());
        var swap = new ModSwap(penumbra, new OtherManagers(sources), new SwapJournal(Path.Combine(folder, "journal.json")), () => DateTime.UtcNow, m => Log.Information(m));
        updater = new Updater(penumbra, sources, store, swap, new Notices(Notifications, guard, penumbra.OpenMod),
            new UpdaterEnvironment(() => DateTime.UtcNow, work => Task.Run(work), () => ClientState.IsLoggedIn, () => SafeMoment.WhyNot(f => Condition[f], ClientState.IsGPosing),
                                   path => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace, m => Log.Information(m)));
        pictures = new Pictures(sources, Path.Combine(folder, "pictures"), () => DateTime.UtcNow, work => Task.Run(work), m => Log.Information(m));
        pictures.Tidy(Configuration.FirstSource);
        panels = new PenumbraPanels(updater, pictures, Textures, page => Util.OpenLink(page), penumbra.OpenMod);
        penumbra.ModAdded += updater.ModAdded;
        penumbra.ModDeleted += updater.ModDeleted;
        penumbra.ModMoved += updater.ModMoved;
        PluginInterface.UiBuilder.OpenConfigUi += penumbra.OpenSettings;
        PluginInterface.UiBuilder.OpenMainUi += penumbra.OpenSettings;
        Framework.Update += OnUpdate;
    }

    private void OnUpdate(IFramework framework) => guard.Run("update", () =>
    {
        penumbra.KeepSection();
        updater.Tick();
    });

    public void Dispose()
    {
        Framework.Update -= OnUpdate;
        PluginInterface.UiBuilder.OpenConfigUi -= penumbra.OpenSettings;
        PluginInterface.UiBuilder.OpenMainUi -= penumbra.OpenSettings;
        penumbra.Dispose();
        updater.Dispose();
        pictures.Dispose();
        sources.Dispose();
    }
}

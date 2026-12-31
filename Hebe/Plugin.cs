using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using Hebe.Core;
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

#if HEBE_TEST_HARNESS
    [PluginService] private static ITextureReadbackProvider Readback { get; set; } = null!;
    private readonly TestHarness.Harness? harness;
#endif

    private readonly Guarded guard;
    private readonly UpdateSources sources;
    private readonly PenumbraIpc penumbra;
    private readonly Updater updater;
    private readonly Pictures pictures;
    private readonly PenumbraPanels panels;

    public Plugin()
    {
        guard = new Guarded((what, e) => Log.Error(e, $"Hebe: {what}"), () => DateTime.UtcNow);
        string folder = PluginInterface.GetPluginConfigDirectory();
        List<IUpdateSource> sites = [new SolonaArtSource()];
        Action<string> say = m => Log.Information(m), warn = m => Log.Warning(m);
#if HEBE_TEST_HARNESS
        harness = TestHarness.Harness.Open(folder, PluginInterface.IsDev);
        sites.AddRange(harness?.Sites ?? []);
        if (harness != null) (say, warn) = (say + harness.Log, warn + harness.Log);
#endif
        sources = new UpdateSources(sites);
        var store = new SettingsStore(Path.Combine(folder, "hebe.json"), sources.All.Select(s => s.Id), () => DateTime.UtcNow, warn);
        penumbra = new PenumbraIpc(PluginInterface, guard, new QuietLog(warn, () => DateTime.UtcNow).Log, f => panels?.DrawMod(f), f => panels?.DrawPicture(f), () => panels?.DrawSettings());
        IPenumbra mods = penumbra;
        INotices notices = new Notices(Notifications, guard, penumbra.OpenMod);
#if HEBE_TEST_HARNESS
        if (harness != null) (mods, notices) = (harness.Wrap(mods), harness.Wrap(notices));
#endif
        var swap = new ModSwap(mods, new OtherManagers(sources), new SwapJournal(Path.Combine(folder, "journal.json")), () => DateTime.UtcNow, say);
        updater = new Updater(mods, sources, store, swap, notices,
            new UpdaterEnvironment(() => DateTime.UtcNow, work => Task.Run(work), () => ClientState.IsLoggedIn, () => SafeMoment.WhyNot(f => Condition[f], ClientState.IsGPosing),
                                   path => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace, say));
        pictures = new Pictures(sources, Path.Combine(folder, "pictures"), () => DateTime.UtcNow, work => Task.Run(work), say);
        pictures.Tidy(Configuration.FirstSource);
        panels = new PenumbraPanels(updater, pictures, Textures, page => Util.OpenLink(page), penumbra.OpenMod);
        penumbra.ModAdded += updater.ModAdded;
        penumbra.ModDeleted += updater.ModDeleted;
        penumbra.ModMoved += updater.ModMoved;
        PluginInterface.UiBuilder.OpenConfigUi += penumbra.OpenSettings;
        PluginInterface.UiBuilder.OpenMainUi += penumbra.OpenSettings;
#if HEBE_TEST_HARNESS
        harness?.Start(updater, store, pictures, new TestHarness.HarnessGame(() => ClientState.IsLoggedIn, penumbra.OpenMod, penumbra.OpenSettings,
            f => PluginInterface.GetIpcSubscriber<string, string, int>("Penumbra.DeleteMod.V5").InvokeFunc(f, ""), () => TestHarness.Screenshot.Take(Textures, Readback), () => Framework.IsInFrameworkUpdateThread, say));
#endif
        Framework.Update += OnUpdate;
    }

    private void OnUpdate(IFramework framework) => guard.Run("update", () =>
    {
        penumbra.KeepSection();
        updater.Tick();
#if HEBE_TEST_HARNESS
        harness?.Tick();
#endif
    });

    public void Dispose()
    {
        Framework.Update -= OnUpdate;
#if HEBE_TEST_HARNESS
        harness?.Dispose();
#endif
        PluginInterface.UiBuilder.OpenConfigUi -= penumbra.OpenSettings;
        PluginInterface.UiBuilder.OpenMainUi -= penumbra.OpenSettings;
        penumbra.Dispose();
        updater.Dispose();
        pictures.Dispose();
        sources.Dispose();
    }
}

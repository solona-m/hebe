using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace Hebe.Penumbra;

/// <summary>
/// Penumbra over IPC, by label: names and types as in Penumbra.Api (MIT), without its package. The mod's name is always
/// passed empty, because Penumbra falls back to a mod with that name when it doesn't know the folder. Making the
/// subscribers never calls Penumbra, so it may be absent. Game thread only.
/// </summary>
public sealed class PenumbraIpc : IPenumbra, IDisposable
{
    public const int Breaking = 5, Features = 17;
    private const int Success = 0, NothingChanged = 1;
    private const int SettingsTab = 0, ModsTab = 1;

    private readonly Action<string> log;
    private readonly Func<DateTime> now;
    private readonly List<Action> undo = [];
    private readonly Action draw;
    private readonly ICallGateSubscriber<(int, int)> apiVersion;
    private readonly ICallGateSubscriber<IEnumerable<string>, string[]> unsupported;
    private readonly ICallGateSubscriber<string> modDirectory;
    private readonly ICallGateSubscriber<Dictionary<string, string>> modList;
    private readonly ICallGateSubscriber<string, string, int> reload;
    private readonly ICallGateSubscriber<string, int> add;
    private readonly ICallGateSubscriber<string, string, (int, string, bool, bool)> getPath;
    private readonly ICallGateSubscriber<string, string, string, int> setPath;
    private readonly ICallGateSubscriber<Dictionary<Guid, string>> collections;
    private readonly ICallGateSubscriber<Guid, string, string, bool, (int, (bool, int, Dictionary<string, List<string>>, bool)?)> getSettings;
    private readonly ICallGateSubscriber<Guid, string, string, bool, int> inherit;
    private readonly ICallGateSubscriber<Guid, string, string, bool, int> setEnabled;
    private readonly ICallGateSubscriber<Guid, string, string, int, int> setPriority;
    private readonly ICallGateSubscriber<Guid, string, string, string, IReadOnlyList<string>, int> setOptions;
    private readonly ICallGateSubscriber<Guid, string, string, int, (int, (bool, bool, int, Dictionary<string, List<string>>)?, string)> temporary;
    private readonly ICallGateSubscriber<Action, int> registerSection;
    private readonly ICallGateSubscriber<Action, int> unregisterSection;
    private readonly ICallGateSubscriber<int, string, string, int> openWindow;

    private bool? usable;
    private bool registered;
    private DateTime askAgain, registerAgain;

    public event Action<string>? ModAdded;
    public event Action<string>? ModDeleted;
    public event Action<string, string>? ModMoved;

    /// <param name="drawMod">Draws below the enabled box of the mod with this folder.</param>
    /// <param name="drawPicture">Draws between that mod's title and its tabs.</param>
    /// <param name="drawSettings">Draws Hebe's section in Penumbra's settings.</param>
    public PenumbraIpc(IDalamudPluginInterface pi, Guarded guard, Action<string> log, Action<string> drawMod, Action<string> drawPicture, Action drawSettings, Func<DateTime>? now = null)
    {
        this.now = now ?? (() => DateTime.UtcNow);
        this.log = log;
        draw = guard.Wrap("settings section", drawSettings);
        apiVersion = pi.GetIpcSubscriber<(int, int)>("Penumbra.ApiVersion.V5");
        unsupported = pi.GetIpcSubscriber<IEnumerable<string>, string[]>("Penumbra.CheckSupportedFeatures");
        modDirectory = pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory");
        modList = pi.GetIpcSubscriber<Dictionary<string, string>>("Penumbra.GetModList");
        reload = pi.GetIpcSubscriber<string, string, int>("Penumbra.ReloadMod.V5");
        add = pi.GetIpcSubscriber<string, int>("Penumbra.AddMod.V5");
        getPath = pi.GetIpcSubscriber<string, string, (int, string, bool, bool)>("Penumbra.GetModPath.V5");
        setPath = pi.GetIpcSubscriber<string, string, string, int>("Penumbra.SetModPath.V5");
        collections = pi.GetIpcSubscriber<Dictionary<Guid, string>>("Penumbra.GetCollections.V5");
        getSettings = pi.GetIpcSubscriber<Guid, string, string, bool, (int, (bool, int, Dictionary<string, List<string>>, bool)?)>("Penumbra.GetCurrentModSettings.V5");
        inherit = pi.GetIpcSubscriber<Guid, string, string, bool, int>("Penumbra.TryInheritMod.V5");
        setEnabled = pi.GetIpcSubscriber<Guid, string, string, bool, int>("Penumbra.TrySetMod.V5");
        setPriority = pi.GetIpcSubscriber<Guid, string, string, int, int>("Penumbra.TrySetModPriority.V5");
        setOptions = pi.GetIpcSubscriber<Guid, string, string, string, IReadOnlyList<string>, int>("Penumbra.TrySetModSettings.V5");
        temporary = pi.GetIpcSubscriber<Guid, string, string, int, (int, (bool, bool, int, Dictionary<string, List<string>>)?, string)>("Penumbra.QueryTemporaryModSettings.V5");
        registerSection = pi.GetIpcSubscriber<Action, int>("Penumbra.RegisterSettingsSection");
        unregisterSection = pi.GetIpcSubscriber<Action, int>("Penumbra.UnregisterSettingsSection");
        openWindow = pi.GetIpcSubscriber<int, string, string, int>("Penumbra.OpenMainWindow.V5");

        Listen(pi.GetIpcSubscriber<object>("Penumbra.Initialized"), guard.Wrap("Initialized", () => { (usable, registered, registerAgain) = (null, false, default); }));
        Listen(pi.GetIpcSubscriber<object>("Penumbra.Disposed"), guard.Wrap("Disposed", () => { (usable, registered, registerAgain) = (null, false, default); }));
        Listen(pi.GetIpcSubscriber<string, object>("Penumbra.ModAdded"), guard.Wrap<string>("ModAdded", f => ModAdded?.Invoke(f)));
        Listen(pi.GetIpcSubscriber<string, object>("Penumbra.ModDeleted"), guard.Wrap<string>("ModDeleted", f => ModDeleted?.Invoke(f)));
        Listen(pi.GetIpcSubscriber<string, string, object>("Penumbra.ModMoved"), guard.Wrap<string, string>("ModMoved", (a, b) => ModMoved?.Invoke(a, b)));
        Listen(pi.GetIpcSubscriber<string, object>("Penumbra.PostEnabledDraw"), guard.Wrap("mod page", drawMod));
        Listen(pi.GetIpcSubscriber<string, float, float, object>("Penumbra.PreSettingsTabBarDraw"), guard.Wrap<string, float, float>("mod picture", (f, _, _) => drawPicture(f)));
    }

    private void Listen(ICallGateSubscriber<object> gate, Action guarded) { gate.Subscribe(guarded); undo.Add(() => gate.Unsubscribe(guarded)); }
    private void Listen(ICallGateSubscriber<string, object> gate, Action<string> guarded) { gate.Subscribe(guarded); undo.Add(() => gate.Unsubscribe(guarded)); }
    private void Listen(ICallGateSubscriber<string, string, object> gate, Action<string, string> guarded) { gate.Subscribe(guarded); undo.Add(() => gate.Unsubscribe(guarded)); }
    private void Listen(ICallGateSubscriber<string, float, float, object> gate, Action<string, float, float> guarded) { gate.Subscribe(guarded); undo.Add(() => gate.Unsubscribe(guarded)); }

    /// <summary>Asked again when Penumbra starts or stops, and every 5 s while it is missing.</summary>
    public bool Usable
    {
        get
        {
            if (usable == true || (usable == false && now() < askAgain)) return usable.Value;
            askAgain = now().AddSeconds(5);
            try
            {
                var (breaking, features) = apiVersion.InvokeFunc();
                usable = breaking == Breaking && features >= Features;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { usable = false; }
            return usable.Value;
        }
    }

    /// <summary>Every frame: puts Hebe's section in Penumbra's settings, once for each time Penumbra starts.</summary>
    public void KeepSection()
    {
        if (registered || !Usable || now() < registerAgain) return;
        registerAgain = now().AddSeconds(5);
        try { registered = registerSection.InvokeFunc(draw) is Success or NothingChanged; }
        catch (Exception e) when (e is not OutOfMemoryException) { log($"Penumbra didn't take the settings section: {e.Message}"); }
    }

    public void OpenSettings() => Open(SettingsTab, "");
    public void OpenMod(string folder) => Open(ModsTab, folder);

    private void Open(int tab, string folder)
    {
        try { openWindow.InvokeFunc(tab, folder, ""); }
        catch (Exception e) when (e is not OutOfMemoryException) { log($"Penumbra's window didn't open: {e.Message}"); }
    }

    public string? ModRoot() => modDirectory.InvokeFunc();
    public IReadOnlyDictionary<string, string> Mods() => modList.InvokeFunc();
    public void Reload(string folder) => reload.InvokeFunc(folder, "");
    public void Add(string folder) => add.InvokeFunc(folder);

    public string ListPlace(string folder)
    {
        var (code, path, _, _) = getPath.InvokeFunc(folder, "");
        return code == Success ? path : throw new InvalidOperationException($"GetModPath: {code}");
    }

    public bool SetListPlace(string folder, string path) => setPath.InvokeFunc(folder, "", path) == Success;
    public IReadOnlyList<Guid> Collections() => collections.InvokeFunc().Keys.ToList();

    public ModSettings? OwnSettings(Guid collection, string folder)
    {
        var (code, s) = getSettings.InvokeFunc(collection, folder, "", true);
        if (code != Success) throw new InvalidOperationException($"GetCurrentModSettings: {code}");
        return s is var (enabled, priority, options, _) ? new ModSettings(enabled, priority, options.ToDictionary(o => o.Key, o => o.Value.ToList())) : null;
    }

    public void Inherit(Guid collection, string folder) => Check("TryInheritMod", inherit.InvokeFunc(collection, folder, "", true));
    public void SetEnabled(Guid collection, string folder, bool enabled) => Check("TrySetMod", setEnabled.InvokeFunc(collection, folder, "", enabled));
    public void SetPriority(Guid collection, string folder, int priority) => Check("TrySetModPriority", setPriority.InvokeFunc(collection, folder, "", priority));
    public void SetOptions(Guid collection, string folder, string group, IReadOnlyList<string> options) => Check("TrySetModSettings", setOptions.InvokeFunc(collection, folder, "", group, options));

    private static void Check(string call, int code)
    {
        if (code is not (Success or NothingChanged)) throw new InvalidOperationException($"{call}: {code}");
    }

    /// <summary>A setting locked by another plugin answers with an error code and its source.</summary>
    public bool HasTemporarySettings(string folder)
    {
        foreach (var c in Collections())
        {
            var (code, s, _) = temporary.InvokeFunc(c, folder, "", 0);
            if (s != null || code == TemporarySettingDisallowed) return true;
        }
        return false;
    }

    private const int TemporarySettingDisallowed = 19;

    public bool Supports(IReadOnlyList<string> features)
    {
        try { return unsupported.InvokeFunc(features).Length == 0; }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }

    public void Dispose()
    {
        foreach (var u in undo) u();
        undo.Clear();
        if (!registered) return;
        try { unregisterSection.InvokeFunc(draw); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }
}

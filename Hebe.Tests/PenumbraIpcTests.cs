using System.Reflection;
using Dalamud.Plugin;
using Hebe.Penumbra;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

/// <summary>The real IPC class against pretend call gates.</summary>
public class PenumbraIpcTests
{
    private sealed class World
    {
        public readonly Gates Gates = new();
        public readonly PenumbraIpc Ipc;
        public readonly List<string> Drawn = [];
        public (int, int) Version = (PenumbraIpc.Breaking, PenumbraIpc.Features);
        public int RegisterCode, SettingsCode;
        public DateTime Now = new(2027, 1, 1);
        public readonly List<Action> Sections = [];
        public World()
        {
            Gates.Respond = (label, args) =>
            {
                switch (label)
                {
                    case "Penumbra.ApiVersion.V5": return Version;
                    case "Penumbra.RegisterSettingsSection": if (Sections.Contains((Action)args[0]!)) return 1; if (RegisterCode == 0) Sections.Add((Action)args[0]!); return RegisterCode;
                    case "Penumbra.UnregisterSettingsSection": Sections.Remove((Action)args[0]!); return 0;
                    case "Penumbra.GetCurrentModSettings.V5": return (SettingsCode, ((bool, int, Dictionary<string, List<string>>, bool)?)null);
                    default: return 0;
                }
            };
            Ipc = new PenumbraIpc(Gates.Create(), new Guarded((_, _) => { }, () => DateTime.UtcNow), _ => { }, f => Drawn.Add(f), f => Drawn.Add("picture " + f), () => Drawn.Add("section"), () => Now);
        }
    }

    [Fact] // [EDGE-hebe-core-32]
    public void PenumbraReload_RegistersSectionOnce()
    {
        var w = new World();
        w.Ipc.KeepSection();
        w.Ipc.KeepSection();
        Assert.Single(w.Sections);
        w.Gates.Fire("Penumbra.Disposed");
        w.Sections.Clear();   // Penumbra's own list goes with it
        w.Gates.Fire("Penumbra.Initialized");
        w.Ipc.KeepSection();
        w.Ipc.KeepSection();
        Assert.Single(w.Sections)();
        Assert.Equal(["section"], w.Drawn);
    }

    [Fact] // [EDGE-hebe-core-32]
    public void RefusedSection_AskedAgain()
    {
        var w = new World { RegisterCode = 5 };
        w.Ipc.KeepSection();
        w.Ipc.KeepSection();
        Assert.Single(w.Gates.Calls, c => c.Label == "Penumbra.RegisterSettingsSection");   // not every frame
        w.RegisterCode = 0;
        w.Now = w.Now.AddSeconds(6);
        w.Ipc.KeepSection();
        Assert.Single(w.Sections);
    }

    [Fact] // [EDGE-hebe-core-32]
    public void InitializedAfterRegistering_IsNotARefusal()
    {
        var w = new World();
        w.Ipc.KeepSection();
        w.Gates.Fire("Penumbra.Initialized");   // Penumbra opens its calls before it says so
        for (int i = 0; i < 5; i++) { w.Ipc.KeepSection(); w.Now = w.Now.AddSeconds(6); }
        Assert.Equal(2, w.Gates.Calls.Count(c => c.Label == "Penumbra.RegisterSettingsSection"));
        w.Ipc.Dispose();
        Assert.Empty(w.Sections);
    }

    [Fact] // [AC-hebe-core-15]
    public void EveryCallback_KeepsItsErrors()
    {
        var gates = new Gates { Respond = (label, _) => label == "Penumbra.ApiVersion.V5" ? (PenumbraIpc.Breaking, PenumbraIpc.Features) : 0 };
        int errors = 0;
        void Throw() => throw new InvalidOperationException();
        var now = new DateTime(2027, 1, 1);
        var ipc = new PenumbraIpc(gates.Create(), new Guarded((_, _) => errors++, () => now = now.AddMinutes(1)), _ => { }, _ => Throw(), _ => Throw(), Throw);
        ipc.ModAdded += _ => Throw();
        ipc.ModDeleted += _ => Throw();
        ipc.ModMoved += (_, _) => Throw();
        ipc.KeepSection();
        ((Action)gates.Calls.Single(c => c.Label == "Penumbra.RegisterSettingsSection").Args[0]!)();
        Assert.Equal(1, errors);
        Assert.Equal(7, gates.Handlers.Count(h => h.Value.Count > 0));
        foreach (var (label, handlers) in gates.Handlers)
            foreach (var h in handlers) gates.Fire(label, h.Method.GetParameters().Select(p => p.ParameterType == typeof(float) ? (object)1f : "mod").ToArray());
        Assert.Equal(6, errors);   // the other two only note that Penumbra came or went
    }

    [Fact] // [EDGE-hebe-core-36] [EDGE-hebe-previews-19]
    public void Dispose_LeavesNothingInPenumbra()
    {
        var w = new World();
        w.Ipc.KeepSection();
        Assert.Equal(7, w.Gates.Handlers.Sum(h => h.Value.Count));
        w.Ipc.Dispose();
        Assert.Empty(w.Sections);
        Assert.Equal(0, w.Gates.Handlers.Sum(h => h.Value.Count));
    }

    [Fact] // [AC-hebe-core-9]
    public void SettingsButton_OpensPenumbraSettings()
    {
        var w = new World();
        w.Ipc.OpenSettings();
        w.Ipc.OpenMod("Iris");
        var opened = w.Gates.Calls.Where(c => c.Label == "Penumbra.OpenMainWindow.V5").Select(c => c.Args).ToList();
        Assert.Equal([0, "", ""], opened[0]);
        Assert.Equal([1, "Iris", ""], opened[1]);
        Assert.Contains("UiBuilder.OpenConfigUi += penumbra.OpenSettings", Repo.Read("Hebe/Plugin.cs"));
    }

    [Fact] // [AC-hebe-core-8]
    public void ModPage_DrawsForThatFolder()
    {
        var w = new World();
        w.Gates.Fire("Penumbra.PostEnabledDraw", "Iris - by Solona");
        Assert.Equal(["Iris - by Solona"], w.Drawn);
    }

    [Fact] // [AC-hebe-previews-1]
    public void PictureEvent_DrawsForThatFolder()
    {
        var w = new World();
        w.Gates.Fire("Penumbra.PreSettingsTabBarDraw", "Iris - by Solona", 300f, 200f);
        Assert.Equal(["picture Iris - by Solona"], w.Drawn);
    }

    [Theory]
    [InlineData(5, 16)]
    [InlineData(6, 17)]
    [InlineData(4, 99)]
    public void OtherPenumbraVersions_NotUsed(int breaking, int features)
    {
        var w = new World { Version = (breaking, features) };
        Assert.False(w.Ipc.Usable);
        w.Ipc.KeepSection();
        Assert.Empty(w.Sections);
    }

    [Fact]
    public void AnErrorCode_IsNotTakenForInherited()
    {
        var w = new World();
        Assert.Null(w.Ipc.OwnSettings(Guid.NewGuid(), "Iris"));
        w.SettingsCode = 3;
        Assert.Throws<InvalidOperationException>(() => w.Ipc.OwnSettings(Guid.NewGuid(), "Iris"));
    }
}

/// <summary>Stands in for Dalamud's call gates: records calls and keeps the subscribers.</summary>
public sealed class Gates
{
    public Func<string, object?[], object?> Respond = (_, _) => null;
    public readonly List<(string Label, object?[] Args)> Calls = [];
    public readonly Dictionary<string, List<Delegate>> Handlers = [];

    public IDalamudPluginInterface Create()
    {
        var pi = DispatchProxy.Create<IDalamudPluginInterface, PluginProxy>();
        ((PluginProxy)(object)pi).Owner = this;
        return pi;
    }

    public void Fire(string label, params object?[] args) { foreach (var h in Handlers[label].ToList()) h.DynamicInvoke(args); }

    public class PluginProxy : DispatchProxy
    {
        public Gates Owner = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != "GetIpcSubscriber") throw new NotSupportedException(method.Name);
            var gate = Create(method.ReturnType, typeof(GateProxy));
            (((GateProxy)gate).Owner, ((GateProxy)gate).Label) = (Owner, (string)args![0]!);
            return gate;
        }
    }

    public class GateProxy : DispatchProxy
    {
        public Gates Owner = null!;
        public string Label = "";
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (!Owner.Handlers.TryGetValue(Label, out var list)) Owner.Handlers[Label] = list = [];
            switch (method!.Name)
            {
                case "Subscribe": list.Add((Delegate)args![0]!); return null;
                case "Unsubscribe": list.Remove((Delegate)args![0]!); return null;
                default: Owner.Calls.Add((Label, args ?? [])); return Owner.Respond(Label, args ?? []);
            }
        }
    }
}

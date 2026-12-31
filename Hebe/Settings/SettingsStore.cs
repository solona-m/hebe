using System.Text.Json;
using Hebe.Core;

namespace Hebe.Settings;

/// <summary>Owns hebe.json: loads it, and saves changes. A file that can't be opened or read is never replaced by an empty one. Game thread only.</summary>
public sealed class SettingsStore
{
    public static readonly TimeSpan LoadAgain = TimeSpan.FromSeconds(1), SaveAgain = TimeSpan.FromSeconds(10);

    private readonly string file;
    private readonly IReadOnlyList<string> sources;
    private readonly Func<DateTime> now;
    private readonly Action<string> log;
    private DateTime next;
    private bool changed;
    /// <summary>A damaged file's content, until its copy is written.</summary>
    private byte[]? damaged;

    public SettingsStore(string file, IEnumerable<string> sources, Func<DateTime> now, Action<string> log)
    {
        (this.file, this.sources, this.now, this.log) = (file, sources.ToList(), now, log);
        Load();
    }

    /// <summary>False while something else has the file open: until then nothing may be decided or saved.</summary>
    public bool Loaded { get; private set; }
    public Configuration Current { get; private set; } = new();

    public ModRecord? Mod(string folder) => Current.Mods.GetValueOrDefault(folder);

    /// <summary>The mod's record, to be changed.</summary>
    public ModRecord Edit(string folder)
    {
        changed = true;
        if (!Current.Mods.TryGetValue(folder, out var r)) Current.Mods[folder] = r = new ModRecord();
        return r;
    }

    /// <summary>What is kept for a mod from Heliosphere, to be changed.</summary>
    public HeliosphereRecord EditCopy(string id)
    {
        changed = true;
        if (!Current.Heliosphere.TryGetValue(id, out var r)) Current.Heliosphere[id] = r = new HeliosphereRecord();
        return r;
    }

    public void Changed() => changed = true;

    /// <summary>False when it can't be saved now; <see cref="Tick"/> then tries again.</summary>
    public bool SaveNow()
    {
        changed = true;
        if (!Loaded) return false;
        if (!KeepDamaged() || !Current.Save(file))
        {
            next = now() + SaveAgain;
            return false;
        }
        changed = false;
        return true;
    }

    public void Tick()
    {
        if (now() < next) return;
        if (!Loaded) Load();
        else if (changed) SaveNow();
    }

    /// <summary>One last try, whenever the next one was due.</summary>
    public void Close() { if (changed) SaveNow(); }

    private void Load()
    {
        byte[] bytes;
        // opened rather than asked for: File.Exists also says no when access is denied
        try { bytes = File.ReadAllBytes(file); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { Loaded = true; return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (next == default) log($"Hebe's settings can't be opened, so everything waits. {e.Message}");
            next = now() + LoadAgain;
            return;
        }
        (Loaded, next) = (true, default);
        try { Current = Configuration.Parse(bytes); }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            // the player may have turned automatic updates or pictures off in it
            log($"Hebe's settings can't be read, so updates only notify until you choose again. {e.Message}");
            Current = new Configuration { SourceModes = sources.ToDictionary(s => s, _ => UpdateMode.NotifyOnly), HidePictures = true };
            damaged = bytes;
            KeepDamaged();
        }
    }

    private bool KeepDamaged()
    {
        if (damaged == null) return true;
        try { File.WriteAllBytes(file + ".bad", damaged); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        damaged = null;
        return true;
    }
}

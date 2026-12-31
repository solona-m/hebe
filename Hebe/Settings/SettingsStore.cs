using System.Text.Json;
using Hebe.Core;

namespace Hebe.Settings;

/// <summary>Loads and saves hebe.json. A file that can't be read is never replaced by an empty one. Game thread only.</summary>
public sealed class SettingsStore
{
    public static readonly TimeSpan LoadAgain = TimeSpan.FromSeconds(1), SaveAgain = TimeSpan.FromSeconds(10), SaveSeldom = TimeSpan.FromMinutes(1);
    private const int SoonTries = 6;

    private readonly string file;
    private readonly IReadOnlyList<string> sources;
    private readonly Func<DateTime> now;
    private readonly Action<string> log;
    private DateTime next;
    private bool changed;
    private int failed;
    /// <summary>A damaged file or one of another version, to be copied before it may be replaced.</summary>
    private (byte[] Content, string To, bool Replace)? keep;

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

    /// <summary>The mod's record, to be changed for this site. What was remembered for another site goes, except what holds for every site.</summary>
    public ModRecord Edit(string folder, string source)
    {
        var r = Edit(folder);
        if (r.Source != null && r.Source != source)
            Current.Mods[folder] = r = new ModRecord { Choice = r.Choice, WaitingSince = r.WaitingSince, InstalledSha = r.InstalledSha, Unknown = r.Unknown };
        r.Source = source;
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
        if (!Keep() || !Current.Save(file))
        {
            next = now() + (++failed > SoonTries ? SaveSeldom : SaveAgain);   // each try writes the whole file
            return false;
        }
        (changed, failed, next) = (false, 0, default);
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
        try
        {
            Current = Configuration.Parse(bytes);
            changed = Current.Version < Configuration.Format;
            if (Current.Version != Configuration.Format) keep = (bytes, Path.ChangeExtension(file, $".v{Current.Version}.json"), false);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            // the player may have turned automatic updates or pictures off in it
            log($"Hebe's settings can't be read, so updates only notify until you choose again. {e.Message}");
            Current = new Configuration { SourceModes = sources.ToDictionary(s => s, _ => UpdateMode.NotifyOnly), HidePictures = true };
            keep = (bytes, file + ".bad", true);
            Keep();
        }
    }

    /// <summary>Written beside and renamed, so a copy that was cut off never counts as one.</summary>
    private bool Keep()
    {
        if (keep is not var (content, to, replace)) return true;
        try
        {
            if (replace || !File.Exists(to))
            {
                using (var fs = new FileStream(to + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(content);
                    fs.Flush(true);
                }
                File.Move(to + ".tmp", to, replace);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        keep = null;
        return true;
    }
}

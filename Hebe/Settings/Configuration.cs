using System.Text.Json;
using System.Text.Json.Serialization;
using Hebe.Core;
using Hebe.Updates;

namespace Hebe.Settings;

/// <summary>What Hebe remembers about one mod.</summary>
public sealed class ModRecord
{
    /// <summary>The player's choice for this mod; null follows the setting for its source.</summary>
    public UpdateMode? Choice { get; set; }
    /// <summary>The feed's hash when the mod was first seen or last installed.</summary>
    public string? BaselineSha { get; set; }
    /// <summary>Which of the source's mods that hash is for.</summary>
    public string? BaselineKey { get; set; }
    /// <summary>The pack Hebe installed last.</summary>
    public string? InstalledSha { get; set; }
    /// <summary>The player said this copy may be updated although it names another author.</summary>
    public bool AuthorAccepted { get; set; }
    /// <summary>The entry the player picked for a copy without a website.</summary>
    public string? ConfirmedKey { get; set; }
    /// <summary>The player said this copy isn't from the source.</summary>
    public bool Refused { get; set; }
    /// <summary>The pack that failed last, and when: it is tried once a day.</summary>
    public string? TriedSha { get; set; }
    public DateTime? TriedAt { get; set; }
    /// <summary>Since when an update has waited for another plugin's temporary settings.</summary>
    public DateTime? WaitingSince { get; set; }
}

/// <summary>What Hebe remembers about one of Solona's mods on Heliosphere, by Heliosphere's ID: its folder names change with every version.</summary>
public sealed class HeliosphereRecord
{
    /// <summary>Hebe took it over once. If Heliosphere puts its copy back, only the player's click moves it again.</summary>
    public bool Moved { get; set; }
    /// <summary>The player's choice for the copy.</summary>
    public UpdateMode? Choice { get; set; }
    /// <summary>Moves that didn't go through, by the hash of the copy's marker: two folders can hold the same mod in different versions.</summary>
    public Dictionary<string, HeldMove> Held { get; set; } = [];
}

/// <summary>The pack isn't downloaded again by itself while the site and the copy stay as they are.</summary>
public sealed class HeldMove
{
    public string? Pack { get; set; }
    /// <summary>By exact name. Empty when the pack itself didn't work.</summary>
    public List<LostChoice> Missing { get; set; } = [];
}

public sealed class Configuration
{
    public int Version { get; set; } = 1;
    /// <summary>Only what the player chose; a source's own default is never written down.</summary>
    public Dictionary<string, UpdateMode> SourceModes { get; set; } = [];
    /// <summary>By Penumbra's folder name.</summary>
    public Dictionary<string, ModRecord> Mods { get; set; } = [];

    /// <summary>By Heliosphere's ID of the mod.</summary>
    public Dictionary<string, HeliosphereRecord> Heliosphere { get; set; } = [];

    /// <summary>Said this way round because a value left at its default isn't written.</summary>
    public bool HidePictures { get; set; }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, Converters = { new JsonStringEnumConverter() } };

    /// <summary>
    /// A missing file is a fresh install, so the sources' defaults apply. One that can't be read is kept as .bad and the
    /// sources only notify: the player may have turned automatic updates off in it. Pictures stay hidden for the same reason.
    /// </summary>
    public static Configuration Load(string file, IEnumerable<string> sources, Action<string> log)
    {
        if (!File.Exists(file)) return new Configuration();
        try
        {
            var c = JsonSerializer.Deserialize<Configuration>(File.ReadAllBytes(file), Options) ?? throw new JsonException("empty");
            c.SourceModes ??= [];
            c.Mods ??= [];
            foreach (var k in c.Mods.Where(m => m.Value == null).Select(m => m.Key).ToList()) c.Mods.Remove(k);
            c.Heliosphere = (c.Heliosphere ?? []).Where(h => h.Value != null).ToDictionary(h => h.Key, h => h.Value);
            foreach (var h in c.Heliosphere.Values)
            {
                h.Held = (h.Held ?? []).Where(m => m.Value != null).ToDictionary(m => m.Key, m => m.Value);
                foreach (var m in h.Held.Values) m.Missing = (m.Missing ?? []).Where(l => l?.Group != null).ToList();
            }
            return c;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            log($"Hebe's settings can't be read, so updates only notify until you choose again. {e.Message}");
            try { File.Copy(file, file + ".bad", true); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return new Configuration { SourceModes = sources.ToDictionary(s => s, _ => UpdateMode.NotifyOnly), HidePictures = true };
        }
    }

    public bool Save(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using (var fs = new FileStream(file + ".new", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, this, Options);
                fs.Flush(true);
            }
            File.Move(file + ".new", file, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

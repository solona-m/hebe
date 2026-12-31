using System.Text.Json;
using System.Text.Json.Serialization;
using Hebe.Sources;

namespace Hebe;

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

public sealed class Configuration
{
    public int Version { get; set; } = 1;
    /// <summary>Only what the player chose; a source's own default is never written down.</summary>
    public Dictionary<string, UpdateMode> SourceModes { get; set; } = [];
    /// <summary>By Penumbra's folder name.</summary>
    public Dictionary<string, ModRecord> Mods { get; set; } = [];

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

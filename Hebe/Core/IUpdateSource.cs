
namespace Hebe.Core;

/// <summary>A site Hebe can update mods from. solona.art is the only one today.</summary>
public interface IUpdateSource
{
    /// <summary>Its name in the settings, see <see cref="SourceId"/>.</summary>
    string Id { get; }
    string DisplayName { get; }
    /// <summary>What happens until the player chooses otherwise.</summary>
    UpdateMode DefaultMode { get; }
    /// <summary>Reads the list again. A failure throws and leaves the last good list in use.</summary>
    Task Refresh(CancellationToken ct);
    MatchResult Match(InstalledMod mod, string? confirmedKey);
    /// <summary>Leaves the checked pack in <paramref name="file"/>, or throws and leaves nothing.</summary>
    Task Download(Offer offer, string file, IProgress<double>? progress, CancellationToken ct);
}

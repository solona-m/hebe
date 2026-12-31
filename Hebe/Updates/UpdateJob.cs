using Hebe.Core;

namespace Hebe.Updates;

public enum JobStage { Queued, Downloading, Ready, Swapping }

/// <summary>One mod's update, from the queue until it is in place. Game thread only, except <see cref="Progress"/>.</summary>
public sealed class UpdateJob(InstalledMod mod, Offer offer, bool asked)
{
    public InstalledMod Mod { get; } = mod;
    public string Folder => Mod.Folder;
    public Offer Offer { get; } = offer;
    /// <summary>The player pressed the button: it doesn't wait for other plugins' temporary settings.</summary>
    public bool Asked = asked;
    /// <summary>For a copy from Heliosphere: the losses the player saw before pressing the button.</summary>
    public IReadOnlyList<LostChoice> Agreed = [];
    public JobStage Stage;
    public double Progress;
    public PreparedPack? Pack;
    public string? Waiting;
    /// <summary>Held up by something of its own, so the next download needn't wait for it.</summary>
    public bool Blocked;
    /// <summary>The button may end this wait.</summary>
    public bool Skippable;
    /// <summary>What the player was told holds it up.</summary>
    public string? HeldUp;
    public int Refusals;
    /// <summary>For a folder of Heliosphere's making; good for one try.</summary>
    public FolderScan? Scan;
    public bool Scanning;
    public DateTime NextTry;
    public readonly CancellationTokenSource Stop = new();

    public JobProgress Shown => this is { Stage: JobStage.Ready, HeldUp: { } held } ? new JobProgress(held, false, true)
        : new JobProgress(Stage switch
        {
            JobStage.Queued => "waiting for its turn",
            JobStage.Downloading => $"downloading {(int)(Progress * 100)}%",
            JobStage.Ready when Waiting != null => "waiting: " + Waiting,
            _ => "updating",
        }, Stage == JobStage.Ready && Skippable && !Asked, false);
}

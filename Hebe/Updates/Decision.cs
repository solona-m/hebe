using Hebe.Core;
using Hebe.Settings;

namespace Hebe.Updates;

/// <summary>What Hebe thinks of one mod. The first that applies, in this order.</summary>
public enum Verdict
{
    NotOurs,
    /// <summary>The player said so.</summary>
    LeftAlone,
    /// <summary>A copy from Heliosphere the player wants kept there.</summary>
    StaysWithHeliosphere,
    /// <summary>A copy from Heliosphere the site has nothing usable for, or only something older.</summary>
    HeliosphereAhead,
    MayMove,
    /// <summary>It looks like one or more of the sites' mods, but has no link.</summary>
    AskWhich,
    CannotUpdate,
    /// <summary>It names another author than the site does.</summary>
    AskAuthor,
    Newer,
    UpToDate,
}

/// <summary>Which waiting updates of the mod no longer count. Never one that is being put in place.</summary>
public enum JobDrop { Nothing, Unasked, All }

/// <param name="SourceModes">Each site's mode in effect: the player's choice, else the site's default.</param>
/// <param name="Queued">An update of this mod is waiting or running.</param>
public sealed record RuleInput(InstalledMod Mod, MatchResult Match, ModRecord? Record, HeliosphereRecord? Copy, IReadOnlyDictionary<string, UpdateMode> SourceModes, bool Queued, DateTime Now);

/// <summary>The one answer that the page, the notifications, the buttons and the automatic updates all use.</summary>
public sealed record Decision(Verdict Verdict)
{
    /// <summary>Null when it isn't clear which site this is about.</summary>
    public string? Source { get; init; }
    /// <summary>The pack found, or the only one suggested.</summary>
    public Offer? Offer { get; init; }
    public IReadOnlyList<Offer> Suggestions { get; init; } = [];
    public UpdateMode? Choice { get; init; }
    public UpdateMode Mode { get; init; }
    public bool IsNewer { get; init; }
    public bool TriedToday { get; init; }
    public HeldMove? Held { get; init; }
    public bool MovedBefore { get; init; }
    public bool Queued { get; init; }
    public Picture? Picture { get; init; }
    public JobDrop Drop { get; init; }
    /// <summary>First sight of this pack: its hash is to be stored, so that a changed one is noticed.</summary>
    public bool Remember { get; init; }

    /// <summary>The button does something.</summary>
    public bool MayStart => !TriedToday && Verdict is Verdict.UpToDate or Verdict.Newer or Verdict.MayMove;

    public bool StartsByItself => MayStart && Mode == UpdateMode.Automatic
                                  && (Verdict == Verdict.Newer || (Verdict == Verdict.MayMove && !Offer!.AskBeforeMove && Held == null && (!MovedBefore || Queued)));

    /// <summary>Not for a copy from Heliosphere, which stays up to date there: its page is enough.</summary>
    public bool Announces => Verdict == Verdict.Newer && Mode == UpdateMode.NotifyOnly;
}

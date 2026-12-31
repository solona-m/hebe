using Hebe.Core;

namespace Hebe.Updates;

/// <summary>When each site's list is read again, and how that went. Each site by itself: one that is down or slow holds up no other.</summary>
public sealed class SourceChecks(UpdateSources sources, Func<DateTime> now)
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(4);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private sealed class State
    {
        public bool Running;
        public DateTime Next;
        public DateTime? Last;
        public string Status = "Not checked yet.";
    }

    private readonly Dictionary<string, State> states = sources.All.ToDictionary(s => s.Id, _ => new State());

    public IReadOnlyList<IUpdateSource> Due => sources.All.Where(s => states[s.Id] is { Running: false } state && now() >= state.Next).ToList();
    /// <summary>At most once a minute.</summary>
    public bool CanAsk(string site) => states.TryGetValue(site, out var s) && !s.Running && (s.Last is not { } l || now() - l >= Minute);
    public void AskNow(string site) { if (CanAsk(site)) states[site].Next = now(); }
    public DateTime NextOf(string site) => states.TryGetValue(site, out var s) ? s.Next : default;
    public string StatusOf(string site) => states[site] is { Running: true } ? "Checking…" : states[site].Status;

    public void Started(string site) => (states[site].Running, states[site].Last, states[site].Next) = (true, now(), now() + Every);
    public void Ended(string site, string status) => (states[site].Running, states[site].Status) = (false, status);
    public void Failed(string site) => states[site].Running = false;
}

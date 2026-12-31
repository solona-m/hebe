namespace Hebe.Penumbra;

/// <summary>
/// Runs everything other plugins call into. Dalamud calls an event's subscribers in a plain loop, so an exception here
/// would skip every plugin after Hebe: Heliosphere's line on a mod's page, for one. Logs at most once every 5 s.
/// </summary>
public sealed class Guarded(Action<string, Exception> log, Func<DateTime> now)
{
    private DateTime quietUntil;

    public void Run(string what, Action action)
    {
        try { action(); }
        catch (Exception e)
        {
            if (now() < quietUntil) return;
            quietUntil = now() + TimeSpan.FromSeconds(5);
            log(what, e);
        }
    }

    public Action Wrap(string what, Action action) => () => Run(what, action);
    public Action<T> Wrap<T>(string what, Action<T> action) => a => Run(what, () => action(a));
    public Action<T1, T2> Wrap<T1, T2>(string what, Action<T1, T2> action) => (a, b) => Run(what, () => action(a, b));
    public Action<T1, T2, T3> Wrap<T1, T2, T3>(string what, Action<T1, T2, T3> action) => (a, b, c) => Run(what, () => action(a, b, c));
}

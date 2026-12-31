namespace Hebe.Core;

/// <summary>Leaves out a line that was already logged in the last minute, so a failure in every frame doesn't fill the log. For any thread.</summary>
public sealed class QuietLog(Action<string> log, Func<DateTime> now)
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    private readonly Dictionary<string, DateTime> said = new(StringComparer.Ordinal);

    public void Log(string line)
    {
        lock (said)
        {
            var t = now();
            foreach (var old in said.Where(s => t - s.Value >= Every || s.Value > t).Select(s => s.Key).ToList()) said.Remove(old);
            if (!said.TryAdd(line, t)) return;
        }
        log(line);
    }
}

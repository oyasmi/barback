namespace Barback.Core;

/// <summary>Decides which attention events become toast notifications (interaction design §7).</summary>
public sealed class NotificationThrottle(Func<DateTimeOffset>? now = null, TimeSpan? window = null)
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(10);
    private readonly Func<DateTimeOffset>? clock = now;
    private readonly TimeSpan span = window ?? DefaultWindow;
    private readonly Dictionary<string, DateTimeOffset> sentWall = [];
    private readonly Dictionary<string, long> sentTicks = [];
    /// <summary>
    /// Fatal repeats per program are collapsed; log-loss and interrupted-session reports are collapsed globally (one toast
    /// however many programs are affected). Failed or timed-out commands and unconfirmed cleanup always notify.
    /// </summary>
    public bool ShouldNotify(EventRecord e)
    {
        string? key = e.Type switch
        {
            "Fatal" => $"{e.ProgramId}:Fatal",
            "LogIncomplete" or "AppInterrupted" => e.Type,
            _ => null
        };
        if (key is null) return true;
        if (clock is not null)
        {
            lock (sentWall)
            {
                var at = clock();
                if (sentWall.TryGetValue(key, out var previous) && at >= previous && at - previous < span) return false;
                if (sentWall.Count >= 64)
                    foreach (var stale in sentWall.Where(kv => at < kv.Value || at - kv.Value >= span).Select(kv => kv.Key).ToArray()) sentWall.Remove(stale);
                sentWall[key] = at; return true;
            }
        }
        lock (sentTicks)
        {
            var at = Environment.TickCount64;
            var windowMs = (long)Math.Max(0, span.TotalMilliseconds);
            if (sentTicks.TryGetValue(key, out var previous) && at - previous < windowMs) return false;
            if (sentTicks.Count >= 64)
                foreach (var stale in sentTicks.Where(kv => at - kv.Value >= windowMs).Select(kv => kv.Key).ToArray()) sentTicks.Remove(stale);
            sentTicks[key] = at; return true;
        }
    }
}

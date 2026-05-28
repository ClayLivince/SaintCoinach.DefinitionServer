using System.Collections.Concurrent;

namespace DefinitionServer.Services;

public class RateLimitOptions {
    public int MaxSubmitsPerDay { get; set; } = 100;
    public int MaxSubmitsPerMinute { get; set; } = 10;
    public int MaxBadPinsPerHour { get; set; } = 10;
}

/// <summary>
/// In-memory per-user throttling: a daily submit cap, a per-minute burst cap, and a bad-PIN
/// lockout. State is process-local (fine for a single-instance trusted-circle service) and
/// resets on restart.
/// </summary>
public class RateLimiter {
    private readonly RateLimitOptions _opt;
    private readonly ConcurrentDictionary<string, List<DateTime>> _submits = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<DateTime>> _badPins = new(StringComparer.OrdinalIgnoreCase);

    public RateLimiter(RateLimitOptions opt) => _opt = opt;

    /// <summary>True if the user has too many recent failed PIN attempts.</summary>
    public bool IsLockedOut(string user) {
        var list = _badPins.GetOrAdd(user, _ => new List<DateTime>());
        lock (list) {
            Prune(list, TimeSpan.FromHours(1));
            return list.Count >= _opt.MaxBadPinsPerHour;
        }
    }

    public void RecordBadPin(string user) {
        var list = _badPins.GetOrAdd(user, _ => new List<DateTime>());
        lock (list) {
            Prune(list, TimeSpan.FromHours(1));
            list.Add(DateTime.UtcNow);
        }
    }

    public void ResetBadPins(string user) {
        if (_badPins.TryGetValue(user, out var list))
            lock (list) list.Clear();
    }

    /// <summary>
    /// Try to record a submit for the user. Returns false (with an error message) when a cap is hit.
    /// Only call after the PIN is verified so failed attempts don't burn the submit budget.
    /// </summary>
    public bool TryConsumeSubmit(string user, out string? error) {
        var list = _submits.GetOrAdd(user, _ => new List<DateTime>());
        lock (list) {
            var now = DateTime.UtcNow;
            Prune(list, TimeSpan.FromDays(1));

            var inLastMinute = list.Count(t => t >= now.AddMinutes(-1));
            if (inLastMinute >= _opt.MaxSubmitsPerMinute) {
                error = "rate limited: too many submissions per minute";
                return false;
            }
            if (list.Count >= _opt.MaxSubmitsPerDay) {
                error = "rate limited: daily submission limit reached";
                return false;
            }

            list.Add(now);
            error = null;
            return true;
        }
    }

    private static void Prune(List<DateTime> list, TimeSpan window) {
        var cutoff = DateTime.UtcNow - window;
        list.RemoveAll(t => t < cutoff);
    }
}

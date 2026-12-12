using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Control_de_viajes.Services;

public sealed class LoginAttemptLimiter
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private const int PerAccountLimit = 5;
    private const int PerIpLimit = 120;
    private readonly ConcurrentDictionary<string, AttemptWindow> _windows = new();
    private int _operationCount;

    public bool IsBlocked(string accountScope, string? remoteIp)
    {
        var now = DateTimeOffset.UtcNow;
        var account = GetKey("account", accountScope);
        var ip = GetKey("ip", string.IsNullOrWhiteSpace(remoteIp) ? "unknown" : remoteIp);
        return IsBlocked(account, PerAccountLimit, now) || IsBlocked(ip, PerIpLimit, now);
    }

    public void RecordFailure(string accountScope, string? remoteIp)
    {
        var now = DateTimeOffset.UtcNow;
        Record(GetKey("account", accountScope), now);
        Record(GetKey("ip", string.IsNullOrWhiteSpace(remoteIp) ? "unknown" : remoteIp), now);
        PruneOccasionally(now);
    }

    public void RecordSuccess(string accountScope)
    {
        _windows.TryRemove(GetKey("account", accountScope), out _);
    }

    private bool IsBlocked(string key, int limit, DateTimeOffset now)
    {
        if (!_windows.TryGetValue(key, out var window)) return false;
        lock (window)
        {
            ResetIfExpired(window, now);
            return window.Failures >= limit;
        }
    }

    private void Record(string key, DateTimeOffset now)
    {
        var window = _windows.GetOrAdd(key, _ => new AttemptWindow(now));
        lock (window)
        {
            ResetIfExpired(window, now);
            window.Failures++;
        }
    }

    private static void ResetIfExpired(AttemptWindow window, DateTimeOffset now)
    {
        if (now - window.StartedAt < Window) return;
        window.StartedAt = now;
        window.Failures = 0;
    }

    private void PruneOccasionally(DateTimeOffset now)
    {
        if (Interlocked.Increment(ref _operationCount) % 256 != 0 || _windows.Count < 10_000) return;
        foreach (var entry in _windows)
        {
            lock (entry.Value)
            {
                if (now - entry.Value.StartedAt >= Window)
                    _windows.TryRemove(entry.Key, out _);
            }
        }
    }

    private static string GetKey(string kind, string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value.Trim().ToUpperInvariant()));
        return $"{kind}:{Convert.ToHexString(bytes)}";
    }

    private sealed class AttemptWindow(DateTimeOffset startedAt)
    {
        public DateTimeOffset StartedAt { get; set; } = startedAt;
        public int Failures { get; set; }
    }
}

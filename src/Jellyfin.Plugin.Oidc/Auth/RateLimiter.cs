using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// A small in-memory sliding-window rate limiter.
/// </summary>
public sealed class RateLimiter
{
    private readonly int _limit;
    private readonly TimeSpan _window;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _hits = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="RateLimiter"/> class.
    /// </summary>
    /// <param name="limit">Maximum attempts per window.</param>
    /// <param name="window">Window length.</param>
    /// <param name="clock">Clock override for tests.</param>
    public RateLimiter(int limit, TimeSpan window, Func<DateTimeOffset>? clock = null)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        _limit = limit;
        _window = window;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Records an attempt if the key is under the limit.
    /// </summary>
    /// <param name="key">The limiter key (user id or IP).</param>
    /// <returns>True when the attempt may proceed.</returns>
    public bool TryAcquire(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            key = "unknown";
        }

        var now = _clock();
        lock (_gate)
        {
            var queue = _hits.GetOrAdd(key, _ => new Queue<DateTimeOffset>());
            var cutoff = now - _window;
            while (queue.Count > 0 && queue.Peek() <= cutoff)
            {
                queue.Dequeue();
            }

            if (queue.Count >= _limit)
            {
                return false;
            }

            queue.Enqueue(now);
            return true;
        }
    }

    /// <summary>
    /// Current attempt count for a key.
    /// </summary>
    /// <param name="key">The limiter key.</param>
    /// <returns>The number of attempts in the window.</returns>
    public int Count(string key)
    {
        lock (_gate)
        {
            if (!_hits.TryGetValue(key, out var queue))
            {
                return 0;
            }

            var cutoff = _clock() - _window;
            while (queue.Count > 0 && queue.Peek() <= cutoff)
            {
                queue.Dequeue();
            }

            return queue.Count;
        }
    }
}

/// <summary>
/// The two rate limits applied to TV linking: per user and per IP.
/// </summary>
public sealed class LinkRateLimits
{
    /// <summary>Gets the per-user limiter.</summary>
    public RateLimiter PerUser { get; } = new(8, TimeSpan.FromMinutes(10));

    /// <summary>Gets the per-IP limiter.</summary>
    public RateLimiter PerIp { get; } = new(30, TimeSpan.FromMinutes(10));
}

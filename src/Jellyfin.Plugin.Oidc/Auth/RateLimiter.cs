using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// A small in-memory sliding-window rate limiter. Keys with no recent activity
/// are swept out, and the number of live keys has a hard ceiling (the oldest is
/// dropped), so a flood of distinct keys cannot grow the dictionary for ever.
/// </summary>
public sealed class RateLimiter
{
    private const int SweepEvery = 128;

    /// <summary>Default maximum number of live keys kept by one limiter.</summary>
    public const int DefaultMaxKeys = 4096;

    private readonly int _limit;
    private readonly TimeSpan _window;
    private readonly int _maxKeys;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _hits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _order = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private long _sequence;
    private int _operations;

    /// <summary>
    /// Initializes a new instance of the <see cref="RateLimiter"/> class.
    /// </summary>
    /// <param name="limit">Maximum attempts per window.</param>
    /// <param name="window">Window length.</param>
    /// <param name="clock">Clock override for tests.</param>
    /// <param name="maxKeys">Maximum number of live keys; the oldest is dropped when it is reached.</param>
    public RateLimiter(int limit, TimeSpan window, Func<DateTimeOffset>? clock = null, int maxKeys = DefaultMaxKeys)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        if (maxKeys < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxKeys));
        }

        _limit = limit;
        _window = window;
        _maxKeys = maxKeys;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Gets the number of keys currently tracked. Used by tests and by the sweep.
    /// </summary>
    public int KeyCount
    {
        get
        {
            lock (_gate)
            {
                return _hits.Count;
            }
        }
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
            if (!_hits.TryGetValue(key, out var queue))
            {
                // Bound the dictionary itself, not just its lifetime: distinct
                // source IPs arriving faster than the sweep can run would
                // otherwise grow it with every request. Drop the oldest key.
                EvictOldestLocked();
                queue = new Queue<DateTimeOffset>();
                _hits[key] = queue;
                _order[key] = ++_sequence;
            }

            var cutoff = now - _window;
            while (queue.Count > 0 && queue.Peek() <= cutoff)
            {
                queue.Dequeue();
            }

            if (queue.Count >= _limit)
            {
                MaybeSweep();
                return false;
            }

            queue.Enqueue(now);
            MaybeSweep();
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

    /// <summary>
    /// Removes keys whose attempts have all left the window.
    /// </summary>
    /// <returns>The number of keys removed.</returns>
    public int Sweep()
    {
        lock (_gate)
        {
            return SweepLocked();
        }
    }

    private int SweepLocked()
    {
        var cutoff = _clock() - _window;
        var removed = 0;
        foreach (var pair in _hits)
        {
            // Mirror TryAcquire: drop only the hits that have left the window,
            // then remove the key only when nothing live is left. Testing the
            // oldest hit alone would throw away newer hits that still count.
            while (pair.Value.Count > 0 && pair.Value.Peek() <= cutoff)
            {
                pair.Value.Dequeue();
            }

            if (pair.Value.Count == 0 && _hits.TryRemove(pair.Key, out _))
            {
                _order.Remove(pair.Key);
                removed++;
            }
        }

        return removed;
    }

    /// <summary>
    /// Makes room for one new key when the hard ceiling has been reached. The
    /// key that has been tracked longest (the oldest still-live key) is dropped,
    /// so a distributed flood keeps at most <c>maxKeys</c> entries.
    /// </summary>
    private void EvictOldestLocked()
    {
        while (_hits.Count >= _maxKeys && _order.Count > 0)
        {
            var oldest = _order.MinBy(pair => pair.Value).Key;
            _order.Remove(oldest);
            _hits.TryRemove(oldest, out _);
        }
    }

    private void MaybeSweep()
    {
        if (++_operations < SweepEvery)
        {
            return;
        }

        _operations = 0;
        SweepLocked();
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

/// <summary>
/// The rate limit applied to starting a sign-in. Every start triggers provider
/// discovery, so this is the cheapest place to stop a flood.
/// </summary>
public sealed class SignInRateLimits
{
    /// <summary>Gets the per-IP limiter for /sso/start.</summary>
    public RateLimiter PerIp { get; } = new(60, TimeSpan.FromMinutes(1));

    /// <summary>
    /// Gets the per-IP limiter for recording pending approval requests. Group,
    /// e-mail and account checks have already run, so this only stops one
    /// network filling the administrator's queue.
    /// </summary>
    public RateLimiter PendingPerIp { get; } = new(30, TimeSpan.FromMinutes(1));
}

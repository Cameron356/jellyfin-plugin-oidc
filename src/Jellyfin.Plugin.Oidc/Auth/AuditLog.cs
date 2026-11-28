using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// One audit record. Never contains tokens, codes or secrets.
/// </summary>
/// <param name="Time">When it happened (UTC).</param>
/// <param name="Event">Event name, for example sign-in or refused.</param>
/// <param name="User">Username involved, if any.</param>
/// <param name="Detail">Short non-sensitive detail.</param>
public sealed record AuditEntry(DateTimeOffset Time, string Event, string? User, string? Detail);

/// <summary>
/// Bounded in-memory audit log shown on the admin config page.
/// </summary>
public sealed class AuditLog
{
    private readonly Queue<AuditEntry> _entries = new();
    private readonly int _capacity;
    private readonly object _gate = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="AuditLog"/> class.
    /// </summary>
    /// <param name="capacity">How many entries to keep. Defaults to 100.</param>
    public AuditLog(int capacity = 100)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        _capacity = capacity;
    }

    /// <summary>
    /// Adds an entry.
    /// </summary>
    /// <param name="entry">The entry.</param>
    public void Add(AuditEntry entry)
    {
        lock (_gate)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > _capacity)
            {
                _entries.Dequeue();
            }
        }
    }

    /// <summary>
    /// Adds an entry with the current time.
    /// </summary>
    /// <param name="eventName">Event name.</param>
    /// <param name="user">Username, if any.</param>
    /// <param name="detail">Detail, if any.</param>
    public void Add(string eventName, string? user, string? detail) =>
        Add(new AuditEntry(DateTimeOffset.UtcNow, eventName, user, detail));

    /// <summary>
    /// Returns the most recent entries, newest first.
    /// </summary>
    /// <param name="max">Maximum entries to return.</param>
    /// <returns>The entries.</returns>
    public IReadOnlyList<AuditEntry> Recent(int max = 100)
    {
        lock (_gate)
        {
            return _entries.Reverse().Take(max).ToList();
        }
    }
}

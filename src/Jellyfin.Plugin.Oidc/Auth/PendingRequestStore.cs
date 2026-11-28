using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// A sign-in that has been allowed through the group/e-mail/account checks but
/// is waiting for an administrator to choose the Jellyfin account. Nothing here
/// is linked or signed in until an administrator approves it.
/// </summary>
/// <param name="Id">Opaque request id used by the admin page.</param>
/// <param name="Issuer">Normalized issuer.</param>
/// <param name="Subject">The provider's stable subject identifier.</param>
/// <param name="Username">The provider's username claim (display only).</param>
/// <param name="Email">The provider's e-mail claim, if any (display only).</param>
/// <param name="EmailVerified">The email_verified claim, if present.</param>
/// <param name="Groups">The provider's groups (display only).</param>
/// <param name="CreatedAt">When the request was recorded (UTC).</param>
/// <param name="SuggestedUserId">The case-insensitive username match, if any.</param>
/// <param name="SuggestedUsername">The matched Jellyfin username, if any.</param>
public sealed record PendingRequest(
    Guid Id,
    string Issuer,
    string Subject,
    string Username,
    string? Email,
    bool? EmailVerified,
    IReadOnlyList<string> Groups,
    DateTimeOffset CreatedAt,
    Guid? SuggestedUserId,
    string? SuggestedUsername);

/// <summary>
/// Keeps pending first sign-ins in memory. The list is capped (oldest dropped)
/// so an attacker cannot grow it without bound. One identity has at most one
/// pending request; signing in again refreshes that request instead of adding
/// duplicates.
/// </summary>
public sealed class PendingRequestStore
{
    /// <summary>The default maximum number of pending requests.</summary>
    public const int DefaultCapacity = 100;

    private const int MaxGroups = 50;
    private const int MaxGroupLength = 128;

    private readonly object _gate = new();
    private readonly List<PendingRequest> _entries = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly int _capacity;

    /// <summary>
    /// Initializes a new instance of the <see cref="PendingRequestStore"/> class.
    /// </summary>
    /// <param name="capacity">Maximum pending requests (oldest dropped).</param>
    /// <param name="clock">Clock override for tests.</param>
    public PendingRequestStore(int capacity = DefaultCapacity, Func<DateTimeOffset>? clock = null)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        _capacity = capacity;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Gets the maximum number of requests kept.
    /// </summary>
    public int Capacity => _capacity;

    /// <summary>
    /// Gets the number of pending requests.
    /// </summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// Records a request, or refreshes the existing one for the same identity.
    /// All strings are cleaned of control characters and length-capped before
    /// they are stored.
    /// </summary>
    /// <param name="issuer">Normalized issuer.</param>
    /// <param name="subject">The provider's stable subject identifier.</param>
    /// <param name="username">The username claim.</param>
    /// <param name="email">The e-mail claim, if any.</param>
    /// <param name="emailVerified">The email_verified claim, if present.</param>
    /// <param name="groups">The group claims.</param>
    /// <param name="suggestedUserId">The username match, if any.</param>
    /// <param name="suggestedUsername">The matched Jellyfin username, if any.</param>
    /// <returns>The stored request.</returns>
    public PendingRequest AddOrUpdate(
        string issuer,
        string subject,
        string? username,
        string? email,
        bool? emailVerified,
        IReadOnlyCollection<string>? groups,
        Guid? suggestedUserId,
        string? suggestedUsername)
    {
        var cleanIssuer = SafeText.Clean(issuer, 512)
            ?? throw new ArgumentException("An issuer is required.", nameof(issuer));
        var cleanSubject = SafeText.Clean(subject, 512)
            ?? throw new ArgumentException("A subject is required.", nameof(subject));

        var cleanUsername = SafeText.Clean(username, 128) ?? "(no username)";
        var cleanEmail = SafeText.Clean(email, 256);
        var cleanSuggested = SafeText.Clean(suggestedUsername, 128);
        var cleanGroups = (groups ?? Array.Empty<string>())
            .Select(group => SafeText.Clean(group, MaxGroupLength))
            .Where(group => !string.IsNullOrEmpty(group))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxGroups)
            .Select(group => group!)
            .ToArray();

        lock (_gate)
        {
            var existingIndex = _entries.FindIndex(entry =>
                string.Equals(entry.Issuer, cleanIssuer, StringComparison.Ordinal)
                && string.Equals(entry.Subject, cleanSubject, StringComparison.Ordinal));

            if (existingIndex >= 0)
            {
                var existing = _entries[existingIndex];
                var refreshed = existing with
                {
                    Username = cleanUsername,
                    Email = cleanEmail,
                    EmailVerified = emailVerified,
                    Groups = cleanGroups,
                    SuggestedUserId = suggestedUserId,
                    SuggestedUsername = cleanSuggested,
                };

                _entries[existingIndex] = refreshed;
                return refreshed;
            }

            if (_entries.Count >= _capacity)
            {
                var oldest = 0;
                for (var i = 1; i < _entries.Count; i++)
                {
                    if (_entries[i].CreatedAt < _entries[oldest].CreatedAt)
                    {
                        oldest = i;
                    }
                }

                _entries.RemoveAt(oldest);
            }

            var request = new PendingRequest(
                Guid.NewGuid(),
                cleanIssuer,
                cleanSubject,
                cleanUsername,
                cleanEmail,
                emailVerified,
                cleanGroups,
                _clock(),
                suggestedUserId,
                cleanSuggested);

            _entries.Add(request);
            return request;
        }
    }

    /// <summary>
    /// Gets every pending request, newest first.
    /// </summary>
    /// <returns>A snapshot.</returns>
    public IReadOnlyList<PendingRequest> All()
    {
        lock (_gate)
        {
            return _entries
                .OrderByDescending(entry => entry.CreatedAt)
                .ToList();
        }
    }

    /// <summary>
    /// Finds one request.
    /// </summary>
    /// <param name="id">The request id.</param>
    /// <returns>The request, or null.</returns>
    public PendingRequest? Find(Guid id)
    {
        lock (_gate)
        {
            return _entries.FirstOrDefault(entry => entry.Id == id);
        }
    }

    /// <summary>
    /// Removes one request.
    /// </summary>
    /// <param name="id">The request id.</param>
    /// <param name="request">The removed request, if it was there.</param>
    /// <returns>True when a request was removed.</returns>
    public bool TryRemove(Guid id, out PendingRequest? request)
    {
        lock (_gate)
        {
            var index = _entries.FindIndex(entry => entry.Id == id);
            if (index < 0)
            {
                request = null;
                return false;
            }

            request = _entries[index];
            _entries.RemoveAt(index);
            return true;
        }
    }
}

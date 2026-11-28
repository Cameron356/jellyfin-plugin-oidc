using System;
using System.Collections.Concurrent;
using Duende.IdentityModel.OidcClient;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// One pending authorization flow, kept server side between the redirect to the
/// provider and the callback.
/// </summary>
public sealed class LoginStateEntry
{
    /// <summary>Gets the Duende authorization state (state value, PKCE verifier).</summary>
    public required AuthorizeState State { get; init; }

    /// <summary>Gets the nonce we generated and expect back in the ID token.</summary>
    public required string Nonce { get; init; }

    /// <summary>Gets the validated local path to return to after sign-in.</summary>
    public required string ReturnUrl { get; init; }

    /// <summary>Gets when this entry expires.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Gets or sets the raw callback query, captured on the callback request.</summary>
    public string? CallbackQuery { get; set; }
}

/// <summary>
/// In-memory, single-use store for pending authorization flows. A restart simply
/// invalidates flows that are in flight, which is harmless.
/// </summary>
public sealed class LoginStateStore
{
    /// <summary>Default maximum number of pending flows kept at once.</summary>
    public const int DefaultMaxEntries = 2048;

    private readonly ConcurrentDictionary<string, LoginStateEntry> _entries = new(StringComparer.Ordinal);
    private readonly TimeSpan _lifetime;
    private readonly int _maxEntries;
    private readonly Func<DateTimeOffset> _clock;

    /// <summary>
    /// Initializes a new instance of the <see cref="LoginStateStore"/> class.
    /// </summary>
    /// <param name="lifetime">How long a flow may take. Defaults to 10 minutes.</param>
    /// <param name="clock">Clock override for tests.</param>
    /// <param name="maxEntries">Maximum number of pending flows.</param>
    public LoginStateStore(
        TimeSpan? lifetime = null,
        Func<DateTimeOffset>? clock = null,
        int maxEntries = DefaultMaxEntries)
    {
        if (maxEntries < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntries));
        }

        _lifetime = lifetime ?? TimeSpan.FromMinutes(10);
        _maxEntries = maxEntries;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Gets the maximum number of pending flows.
    /// </summary>
    public int MaxEntries => _maxEntries;

    /// <summary>
    /// Gets the number of pending flows right now.
    /// </summary>
    public int Count => _entries.Count;

    /// <summary>
    /// Stores a flow and returns the opaque handle to remember in the cookie, or
    /// null when the store is full (the caller should ask the browser to retry).
    /// </summary>
    /// <param name="entry">The entry (its ExpiresAt should already be set).</param>
    /// <returns>The handle, or null when there is no room.</returns>
    public string? Add(LoginStateEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Cleanup();
        if (_entries.Count >= _maxEntries)
        {
            return null;
        }

        var handle = Tokens.Random(32);
        _entries[handle] = entry;
        return handle;
    }

    /// <summary>
    /// Gets a flow without consuming it.
    /// </summary>
    /// <param name="handle">The handle from the cookie.</param>
    /// <param name="entry">The entry.</param>
    /// <returns>True when found and not expired.</returns>
    public bool TryGet(string? handle, out LoginStateEntry entry)
    {
        entry = null!;
        if (string.IsNullOrEmpty(handle) || !_entries.TryGetValue(handle, out var found))
        {
            return false;
        }

        if (found.ExpiresAt <= _clock())
        {
            _entries.TryRemove(handle, out _);
            return false;
        }

        entry = found;
        return true;
    }

    /// <summary>
    /// Gets and removes a flow. A handle can only be completed once.
    /// </summary>
    /// <param name="handle">The handle from the cookie.</param>
    /// <param name="entry">The entry.</param>
    /// <returns>True when found and not expired.</returns>
    public bool TryTake(string? handle, out LoginStateEntry entry)
    {
        if (!TryGet(handle, out entry))
        {
            return false;
        }

        return _entries.TryRemove(handle!, out _);
    }

    /// <summary>Removes expired entries.</summary>
    public void Cleanup()
    {
        var now = _clock();
        foreach (var pair in _entries)
        {
            if (pair.Value.ExpiresAt <= now)
            {
                _entries.TryRemove(pair.Key, out _);
            }
        }
    }
}

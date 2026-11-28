using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// A stored binding between one provider identity (issuer + subject) and one
/// Jellyfin user. The subject is the provider's immutable identifier; the
/// username is only a human-readable copy kept for the admin view.
/// </summary>
/// <param name="Issuer">Normalized issuer the subject belongs to.</param>
/// <param name="Subject">The provider's stable subject identifier.</param>
/// <param name="UserId">The bound Jellyfin user id.</param>
/// <param name="Username">Jellyfin username at the time the link was made.</param>
/// <param name="LinkedAt">When the link was made (UTC).</param>
public sealed record AccountLink(string Issuer, string Subject, Guid UserId, string Username, DateTimeOffset LinkedAt);

/// <summary>
/// The outcome of trying to store a link.
/// </summary>
public enum AccountLinkResult
{
    /// <summary>The link was stored.</summary>
    Linked,

    /// <summary>The identity was already linked to the same user.</summary>
    AlreadyLinked,

    /// <summary>The Jellyfin user is already linked to a different identity.</summary>
    UserLinkedToOtherSubject,

    /// <summary>The identity is already linked to a different Jellyfin user.</summary>
    SubjectLinkedToOtherUser,
}

/// <summary>
/// Persists issuer+subject to Jellyfin user links in a small JSON file next to
/// the other plugin settings. Writes go through a temporary file in the same
/// directory and are renamed over the real file, so a crash mid-write cannot
/// leave a half-written link file. A corrupt file is set aside and reported
/// rather than silently replacing every link.
/// </summary>
public sealed class AccountLinkStore
{
    private const int FormatVersion = 1;
    private const string FileName = "account-links.json";
    private const char KeySeparator = '\u001F';

    private static readonly JsonSerializerOptions FileOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly string? _path;
    private readonly object _gate = new();
    private readonly Dictionary<string, AccountLink> _links = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _clock;

    /// <summary>
    /// Initializes a new instance of the <see cref="AccountLinkStore"/> class.
    /// </summary>
    /// <param name="path">File to read and write, or null for memory only.</param>
    /// <param name="clock">Clock override for tests.</param>
    public AccountLinkStore(string? path = null, Func<DateTimeOffset>? clock = null)
    {
        _path = string.IsNullOrWhiteSpace(path) ? null : path;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Load();
    }

    /// <summary>
    /// Gets the last file problem (load or save), or null when all is well.
    /// </summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Gets the number of stored links.
    /// </summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _links.Count;
            }
        }
    }

    /// <summary>
    /// Creates a store that keeps its file in a plugin configuration directory.
    /// </summary>
    /// <param name="directory">Directory for the link file.</param>
    /// <returns>The store.</returns>
    public static AccountLinkStore LoadOrCreate(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return new AccountLinkStore();
        }

        Directory.CreateDirectory(directory);
        return new AccountLinkStore(Path.Combine(directory, FileName));
    }

    /// <summary>
    /// Gets every link, ordered by issuer and then user name.
    /// </summary>
    /// <returns>A snapshot of the links.</returns>
    public IReadOnlyList<AccountLink> All()
    {
        lock (_gate)
        {
            return _links.Values
                .OrderBy(link => link.Issuer, StringComparer.Ordinal)
                .ThenBy(link => link.Username, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>
    /// Finds the link for one identity.
    /// </summary>
    /// <param name="issuer">The issuer.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="link">The link when found.</param>
    /// <returns>True when a link exists.</returns>
    public bool TryGet(string? issuer, string? subject, out AccountLink link)
    {
        link = null!;
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(subject))
        {
            return false;
        }

        lock (_gate)
        {
            return _links.TryGetValue(Key(issuer, subject), out link!);
        }
    }

    /// <summary>
    /// Finds a user's link within one issuer.
    /// </summary>
    /// <param name="issuer">The issuer.</param>
    /// <param name="userId">The Jellyfin user id.</param>
    /// <returns>The link, or null.</returns>
    public AccountLink? FindForUser(string? issuer, Guid userId)
    {
        if (string.IsNullOrWhiteSpace(issuer))
        {
            return null;
        }

        lock (_gate)
        {
            return _links.Values.FirstOrDefault(link =>
                link.UserId == userId
                && string.Equals(link.Issuer, issuer, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// Stores a new link. One Jellyfin user has at most one identity per issuer,
    /// and one identity is only ever bound to one user.
    /// </summary>
    /// <param name="issuer">The issuer.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="userId">The Jellyfin user id.</param>
    /// <param name="username">The Jellyfin username (for display only).</param>
    /// <returns>What happened.</returns>
    public AccountLinkResult Link(string issuer, string subject, Guid userId, string username)
    {
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(subject))
        {
            throw new ArgumentException("An issuer and a subject are required.");
        }

        lock (_gate)
        {
            var key = Key(issuer, subject);
            if (_links.TryGetValue(key, out var existing))
            {
                return existing.UserId == userId
                    ? AccountLinkResult.AlreadyLinked
                    : AccountLinkResult.SubjectLinkedToOtherUser;
            }

            if (_links.Values.Any(link =>
                    link.UserId == userId
                    && string.Equals(link.Issuer, issuer, StringComparison.Ordinal)))
            {
                return AccountLinkResult.UserLinkedToOtherSubject;
            }

            _links[key] = new AccountLink(issuer, subject, userId, username, _clock());
            Persist();
            return AccountLinkResult.Linked;
        }
    }

    /// <summary>
    /// Removes one link.
    /// </summary>
    /// <param name="issuer">The issuer.</param>
    /// <param name="subject">The subject.</param>
    /// <returns>The removed link, or null when there was none.</returns>
    public AccountLink? Unlink(string? issuer, string? subject)
    {
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(subject))
        {
            return null;
        }

        lock (_gate)
        {
            if (!_links.Remove(Key(issuer, subject), out var removed))
            {
                return null;
            }

            Persist();
            return removed;
        }
    }

    private static string Key(string issuer, string subject) => issuer + KeySeparator + subject;

    private void Load()
    {
        if (_path is null || !File.Exists(_path))
        {
            return;
        }

        try
        {
            var file = JsonSerializer.Deserialize<LinkFile>(File.ReadAllBytes(_path), FileOptions);
            if (file?.Links is null)
            {
                return;
            }

            foreach (var entry in file.Links)
            {
                if (string.IsNullOrWhiteSpace(entry.Issuer)
                    || string.IsNullOrWhiteSpace(entry.Subject)
                    || !Guid.TryParse(entry.UserId, out var userId))
                {
                    continue;
                }

                _links[Key(entry.Issuer, entry.Subject)] = new AccountLink(
                    entry.Issuer,
                    entry.Subject,
                    userId,
                    entry.Username ?? string.Empty,
                    entry.LinkedAt);
            }
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or IOException or NotSupportedException)
        {
            _links.Clear();
            LastError = "Could not read the account link file (" + ex.GetType().Name + "). It was set aside as .bad and links must be made again.";
            TrySetAside();
        }
    }

    private void TrySetAside()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            File.Copy(_path, _path + ".bad", overwrite: true);
        }
        catch (Exception)
        {
            // Nothing else to do; LastError already tells the administrator.
        }
    }

    private void Persist()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var file = new LinkFile
            {
                Version = FormatVersion,
                Links = _links.Values.Select(link => new LinkEntry
                {
                    Issuer = link.Issuer,
                    Subject = link.Subject,
                    UserId = link.UserId.ToString("D"),
                    Username = link.Username,
                    LinkedAt = link.LinkedAt,
                }).ToList(),
            };

            var temporary = _path + ".tmp-" + Tokens.Random(6);
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(file, FileOptions));
            try
            {
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception)
            {
                // Best effort (for example on filesystems without Unix modes).
            }

            File.Move(temporary, _path, overwrite: true);
            LastError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // The link still works for this process, but it will not survive a
            // restart. Say so on the admin page instead of failing the sign-in.
            LastError = "Could not save the account link file (" + ex.GetType().Name + "). Links may be lost on restart.";
        }
    }

    private sealed class LinkFile
    {
        [JsonPropertyName("version")]
        public int Version { get; set; } = FormatVersion;

        [JsonPropertyName("links")]
        public List<LinkEntry> Links { get; set; } = new();
    }

    private sealed class LinkEntry
    {
        [JsonPropertyName("issuer")]
        public string Issuer { get; set; } = string.Empty;

        [JsonPropertyName("subject")]
        public string Subject { get; set; } = string.Empty;

        [JsonPropertyName("userId")]
        public string UserId { get; set; } = string.Empty;

        [JsonPropertyName("username")]
        public string Username { get; set; } = string.Empty;

        [JsonPropertyName("linkedAt")]
        public DateTimeOffset LinkedAt { get; set; }
    }
}

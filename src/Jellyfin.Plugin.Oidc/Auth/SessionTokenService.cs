using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// A short-lived session established by a successful OIDC sign-in. It is only
/// used to let the "link a TV" page act on behalf of that user.
/// </summary>
/// <param name="UserId">Jellyfin user id.</param>
/// <param name="Username">Jellyfin username.</param>
/// <param name="SessionId">Random id for this session (CSRF binding).</param>
/// <param name="ExpiresAt">Expiry.</param>
public sealed record LinkSession(Guid UserId, string Username, string SessionId, DateTimeOffset ExpiresAt);

/// <summary>
/// Creates and validates the signed cookie used by the TV-link page, plus the
/// CSRF token bound to it. No server-side state is needed.
/// </summary>
public sealed class SessionTokenService
{
    private const string Prefix = "v1";
    private readonly byte[] _key;

    /// <summary>
    /// Initializes a new instance of the <see cref="SessionTokenService"/> class.
    /// </summary>
    /// <param name="key">HMAC key (at least 32 bytes).</param>
    public SessionTokenService(byte[] key)
    {
        if (key is null || key.Length < 32)
        {
            throw new ArgumentException("The signing key must be at least 32 bytes.", nameof(key));
        }

        _key = key;
    }

    /// <summary>
    /// Loads the signing key from a file, creating it on first use.
    /// </summary>
    /// <param name="directory">Directory to keep the key in.</param>
    /// <returns>A service using the persisted key.</returns>
    public static SessionTokenService LoadOrCreate(string? directory)
    {
        var dir = string.IsNullOrWhiteSpace(directory) ? Path.GetTempPath() : directory;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "cookie-signing.key");

        if (File.Exists(path))
        {
            var existing = File.ReadAllBytes(path);
            if (existing.Length >= 32)
            {
                return new SessionTokenService(existing);
            }
        }

        var key = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(path, key);
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception)
        {
            // Best effort only (for example on filesystems without Unix modes).
        }

        return new SessionTokenService(key);
    }

    /// <summary>
    /// Creates a signed cookie value.
    /// </summary>
    /// <param name="userId">Jellyfin user id.</param>
    /// <param name="username">Jellyfin username.</param>
    /// <param name="now">Current time.</param>
    /// <param name="lifetime">Cookie lifetime.</param>
    /// <returns>The cookie value.</returns>
    public string CreateCookie(Guid userId, string username, DateTimeOffset now, TimeSpan lifetime)
    {
        var sessionId = Tokens.Random(16);
        var payload = new CookiePayload
        {
            Uid = userId.ToString("D"),
            Name = username,
            Sid = sessionId,
            Exp = now.Add(lifetime).ToUnixTimeSeconds(),
        };

        var json = JsonSerializer.SerializeToUtf8Bytes(payload);
        var body = Tokens.Base64Url(json);
        var signature = Tokens.Base64Url(Sign(Prefix + "." + body));
        return Prefix + "." + body + "." + signature;
    }

    /// <summary>
    /// Validates a cookie value.
    /// </summary>
    /// <param name="value">The raw cookie.</param>
    /// <param name="now">Current time.</param>
    /// <param name="session">The session on success.</param>
    /// <returns>True when the cookie is authentic and unexpired.</returns>
    public bool TryValidate(string? value, DateTimeOffset now, out LinkSession session)
    {
        session = null!;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var parts = value.Split('.');
        if (parts.Length != 3 || parts[0] != Prefix)
        {
            return false;
        }

        byte[] expected;
        byte[] actual;
        try
        {
            expected = Sign(Prefix + "." + parts[1]);
            actual = Tokens.FromBase64Url(parts[2]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            return false;
        }

        CookiePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<CookiePayload>(Tokens.FromBase64Url(parts[1]));
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return false;
        }

        if (payload is null
            || !Guid.TryParse(payload.Uid, out var userId)
            || string.IsNullOrEmpty(payload.Name)
            || string.IsNullOrEmpty(payload.Sid)
            || DateTimeOffset.FromUnixTimeSeconds(payload.Exp) <= now)
        {
            return false;
        }

        session = new LinkSession(userId, payload.Name, payload.Sid, DateTimeOffset.FromUnixTimeSeconds(payload.Exp));
        return true;
    }

    /// <summary>
    /// Creates a CSRF token for a session.
    /// </summary>
    /// <param name="session">The session.</param>
    /// <returns>The token.</returns>
    public string CreateCsrfToken(LinkSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return Tokens.Base64Url(Sign("csrf." + session.SessionId));
    }

    /// <summary>
    /// Checks a CSRF token in constant time.
    /// </summary>
    /// <param name="session">The session.</param>
    /// <param name="token">The submitted token.</param>
    /// <returns>True when valid.</returns>
    public bool ValidateCsrfToken(LinkSession session, string? token)
    {
        if (session is null || string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        byte[] actual;
        try
        {
            actual = Tokens.FromBase64Url(token);
        }
        catch (FormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Sign("csrf." + session.SessionId), actual);
    }

    private byte[] Sign(string value) =>
        HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(value));

    private sealed class CookiePayload
    {
        [System.Text.Json.Serialization.JsonPropertyName("uid")]
        public string Uid { get; set; } = string.Empty;

        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [System.Text.Json.Serialization.JsonPropertyName("sid")]
        public string Sid { get; set; } = string.Empty;

        [System.Text.Json.Serialization.JsonPropertyName("exp")]
        public long Exp { get; set; }
    }
}

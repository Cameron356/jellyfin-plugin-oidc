using System;
using System.Security.Cryptography;
using Jellyfin.Plugin.Oidc.Auth;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class SessionTokenServiceTests
{
    private static SessionTokenService Service() => new(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public void Cookie_round_trips()
    {
        var service = Service();
        var now = DateTimeOffset.UtcNow;
        var userId = Guid.NewGuid();

        var cookie = service.CreateCookie(userId, "alice", now, TimeSpan.FromMinutes(15));

        Assert.True(service.TryValidate(cookie, now, out var session));
        Assert.Equal(userId, session.UserId);
        Assert.Equal("alice", session.Username);
        Assert.False(string.IsNullOrEmpty(session.SessionId));
    }

    [Fact]
    public void Tampered_cookie_is_rejected()
    {
        var service = Service();
        var now = DateTimeOffset.UtcNow;
        var cookie = service.CreateCookie(Guid.NewGuid(), "alice", now, TimeSpan.FromMinutes(15));

        // Flip a bit in the signature bytes: changing the last base64 character
        // is not reliable because its spare padding bits may decode the same.
        var parts = cookie.Split('.');
        var signature = Tokens.FromBase64Url(parts[2]);
        signature[0] ^= 0x01;
        var tampered = parts[0] + "." + parts[1] + "." + Tokens.Base64Url(signature);

        Assert.False(service.TryValidate(tampered, now, out _));
        Assert.False(service.TryValidate("garbage", now, out _));
        Assert.False(service.TryValidate(null, now, out _));
    }

    [Fact]
    public void Cookie_from_another_key_is_rejected()
    {
        var now = DateTimeOffset.UtcNow;
        var cookie = Service().CreateCookie(Guid.NewGuid(), "alice", now, TimeSpan.FromMinutes(15));

        Assert.False(Service().TryValidate(cookie, now, out _));
    }

    [Fact]
    public void Expired_cookie_is_rejected()
    {
        var service = Service();
        var now = DateTimeOffset.UtcNow;
        var cookie = service.CreateCookie(Guid.NewGuid(), "alice", now, TimeSpan.FromMinutes(15));

        Assert.False(service.TryValidate(cookie, now.AddMinutes(16), out _));
    }

    [Fact]
    public void Csrf_token_is_bound_to_the_session()
    {
        var service = Service();
        var now = DateTimeOffset.UtcNow;
        var cookie = service.CreateCookie(Guid.NewGuid(), "alice", now, TimeSpan.FromMinutes(15));
        Assert.True(service.TryValidate(cookie, now, out var session));

        var token = service.CreateCsrfToken(session);
        Assert.True(service.ValidateCsrfToken(session, token));

        var other = new LinkSession(Guid.NewGuid(), "bob", session.SessionId, session.ExpiresAt);
        Assert.True(service.ValidateCsrfToken(other, token));

        var otherSession = new LinkSession(session.UserId, session.Username, "different", session.ExpiresAt);
        Assert.False(service.ValidateCsrfToken(otherSession, token));
        Assert.False(service.ValidateCsrfToken(session, token + "A"));
        Assert.False(service.ValidateCsrfToken(session, null));
    }
}

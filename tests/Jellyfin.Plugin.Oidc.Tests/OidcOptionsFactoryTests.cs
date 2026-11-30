using System;
using System.Linq;
using Jellyfin.Plugin.Oidc.Auth;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class OidcOptionsFactoryTests
{
    private static PluginConfiguration Config(string issuer = "https://auth.example.com") => new()
    {
        Issuer = issuer,
        ClientId = "jellyfin",
        ClientSecret = string.Empty,
        Scopes = "profile email",
    };

    [Fact]
    public void Openid_scope_is_always_requested()
    {
        var options = OidcOptionsFactory.Create(Config(), "https://jellyfin.example.com/sso/callback");

        Assert.Contains("openid", options.Scope.Split(' '));
    }

    [Fact]
    public void Empty_secret_means_a_public_client()
    {
        var options = OidcOptionsFactory.Create(Config(), "https://jellyfin.example.com/sso/callback");

        Assert.Null(options.ClientSecret);
    }

    [Fact]
    public void Issuer_trailing_slash_is_trimmed()
    {
        var options = OidcOptionsFactory.Create(Config("https://auth.example.com/"), "https://jellyfin.example.com/sso/callback");

        Assert.Equal("https://auth.example.com", options.Authority);
    }

    [Fact]
    public void Plain_http_is_refused_for_public_hosts()
    {
        Assert.Throws<InvalidOperationException>(() =>
            OidcOptionsFactory.Create(Config("http://auth.example.com"), "https://jellyfin.example.com/sso/callback"));
    }

    [Fact]
    public void Plain_http_is_allowed_for_loopback_and_private_hosts()
    {
        Assert.NotNull(OidcOptionsFactory.Create(Config("http://127.0.0.1:8080/default"), "http://127.0.0.1:8096/sso/callback"));
        Assert.NotNull(OidcOptionsFactory.Create(Config("http://localhost:8080"), "http://127.0.0.1:8096/sso/callback"));
        Assert.NotNull(OidcOptionsFactory.Create(Config("http://10.243.0.10:8080/default"), "http://127.0.0.1:8096/sso/callback"));
    }

    [Fact]
    public void Invalid_issuer_is_refused()
    {
        Assert.Throws<InvalidOperationException>(() => OidcOptionsFactory.ValidateIssuer("not a url"));
        Assert.Throws<InvalidOperationException>(() => OidcOptionsFactory.ValidateIssuer("ftp://example.com"));
    }

    [Fact]
    public void Private_address_detection()
    {
        Assert.True(OidcOptionsFactory.IsLoopbackOrPrivate("127.0.0.1"));
        Assert.True(OidcOptionsFactory.IsLoopbackOrPrivate("::1"));
        Assert.True(OidcOptionsFactory.IsLoopbackOrPrivate("10.1.2.3"));
        Assert.True(OidcOptionsFactory.IsLoopbackOrPrivate("10.2.3.4"));
        Assert.True(OidcOptionsFactory.IsLoopbackOrPrivate("172.20.0.1"));
        Assert.False(OidcOptionsFactory.IsLoopbackOrPrivate("172.32.0.1"));
        Assert.False(OidcOptionsFactory.IsLoopbackOrPrivate("203.0.113.10"));
        Assert.False(OidcOptionsFactory.IsLoopbackOrPrivate("auth.example.com"));
    }
}

public class AuditLogTests
{
    [Fact]
    public void Keeps_only_the_configured_number_of_entries()
    {
        var log = new AuditLog(3);
        for (var i = 0; i < 5; i++)
        {
            log.Add("sign-in", "user" + i, null);
        }

        var entries = log.Recent();
        Assert.Equal(3, entries.Count);
        Assert.Equal(new[] { "user4", "user3", "user2" }, entries.Select(e => e.User).ToArray());
    }

    [Fact]
    public void Recent_returns_newest_first()
    {
        var log = new AuditLog(10);
        log.Add("refused", "alice", "NotInAllowedGroup");
        log.Add("tv-link", "bob", "Living Room TV");

        var entries = log.Recent();
        Assert.Equal("tv-link", entries[0].Event);
        Assert.Equal("bob", entries[0].User);
    }
}

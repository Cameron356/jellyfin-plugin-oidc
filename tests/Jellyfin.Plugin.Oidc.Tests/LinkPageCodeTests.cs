using System;
using Jellyfin.Plugin.Oidc.Auth;
using Jellyfin.Plugin.Oidc.Web;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class LinkPageCodeTests
{
    private static LinkSession Session() =>
        new(Guid.NewGuid(), "alice", "session-id", DateTimeOffset.UtcNow.AddMinutes(15));

    [Fact]
    public void Link_form_pre_fills_a_six_digit_code()
    {
        var html = Pages.LinkForm(Session(), "csrf-token", "123456");

        Assert.Contains("value=\"123456\"", html);
        Assert.Contains("const initialCode = \"123456\";", html);
    }

    [Fact]
    public void Link_form_ignores_an_invalid_code()
    {
        var html = Pages.LinkForm(Session(), "csrf-token", "12345");

        Assert.Contains("value=\"\"", html);
        Assert.Contains("const initialCode = \"\";", html);
    }

    [Fact]
    public void Link_form_never_echoes_a_hostile_code()
    {
        const string hostile = "\"></script><script>alert(1)</script>";

        var html = Pages.LinkForm(Session(), "csrf-token", hostile);

        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.DoesNotContain("alert(1)", html);
        Assert.Contains("const initialCode = \"\";", html);
    }

    [Fact]
    public void Link_sign_in_carries_the_code_through_the_provider()
    {
        var html = Pages.LinkSignIn("Sign in", "123456");

        Assert.Contains(
            "returnUrl=%2Fsso%2Flink%3Fcode%3D123456",
            html);
    }

    [Fact]
    public void Link_sign_in_without_a_code_uses_the_plain_link_page()
    {
        var html = Pages.LinkSignIn("Sign in");

        Assert.Contains("returnUrl=%2Fsso%2Flink\"", html);
        Assert.DoesNotContain("%3Fcode%3D", html);
    }

    [Fact]
    public void Link_sign_in_ignores_an_invalid_code()
    {
        var html = Pages.LinkSignIn("Sign in", "abcdef");

        Assert.DoesNotContain("abcdef", html);
        Assert.Contains("returnUrl=%2Fsso%2Flink\"", html);
    }

    [Fact]
    public void Link_form_still_requires_the_confirmation()
    {
        var html = Pages.LinkForm(Session(), "csrf-token", "123456");

        Assert.Contains("id=\"confirm\" hidden", html);
        Assert.Contains("Yes, sign in", html);
        Assert.Contains("/sso/link/lookup", html);
    }
}

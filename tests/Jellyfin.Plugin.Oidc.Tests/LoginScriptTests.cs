using System;
using Jellyfin.Plugin.Oidc.Web;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class LoginScriptTests
{
    [Fact]
    public void Login_script_is_a_no_op_when_disabled()
    {
        var script = Pages.LoginScript("Sign in with the test provider", false, "https://jellyfin.example.com");

        Assert.Contains("\"enabled\":false", script);
        Assert.Contains("return;", script);
    }

    [Fact]
    public void Login_script_carries_the_button_text_and_public_base_url()
    {
        var script = Pages.LoginScript("Sign in with Pocket ID", true, "https://jellyfin.example.com/");

        Assert.Contains("\"enabled\":true", script);
        Assert.Contains("Sign in with Pocket ID", script);
        Assert.Contains("https://jellyfin.example.com/", script);
        Assert.Contains("/sso/link?code=", script);
        Assert.Contains("/sso/start", script);
    }

    [Fact]
    public void Login_script_escapes_a_hostile_button_text()
    {
        var script = Pages.LoginScript("</script><script>alert(1)</script>", true, string.Empty);

        Assert.DoesNotContain("</script>", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\\u003C", script);
    }

    [Fact]
    public void Login_script_keeps_the_quick_connect_secret_out_of_urls()
    {
        var script = Pages.LoginScript("Sign in", true, "https://jellyfin.example.com");

        // The browser is opened at the link page with the six-digit code. The
        // secret only goes to Jellyfin's own Connect endpoint and to
        // AuthenticateWithQuickConnect through the ApiClient.
        Assert.Contains("openExternal(linkUrl(code))", script);
        Assert.Contains("/sso/link?code=", script);
        Assert.Contains("encodeURIComponent", script);
    }

    [Fact]
    public void Login_script_detects_app_shells()
    {
        var script = Pages.LoginScript("Sign in", true, string.Empty);

        Assert.Contains("NativeShell", script);
        Assert.Contains("openUrl", script);
        Assert.Contains("NativeInterface", script);
        Assert.Contains("QuickConnect/Initiate", script);
        Assert.Contains("QuickConnect/Connect", script);
        Assert.Contains("quickConnect", script);
    }

    [Fact]
    public void Login_script_falls_back_to_a_normal_navigation_in_a_browser()
    {
        var script = Pages.LoginScript("Sign in", true, string.Empty);

        Assert.Contains("isAppShell()", script);
        Assert.Contains("window.location.assign(startUrl())", script);
    }
}

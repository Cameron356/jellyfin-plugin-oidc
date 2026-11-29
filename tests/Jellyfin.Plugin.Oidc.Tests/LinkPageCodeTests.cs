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
    public void Link_form_with_a_url_code_renders_an_empty_input()
    {
        var html = Pages.LinkForm(Session(), "csrf-token", "123456", codeFromUrl: true);

        Assert.DoesNotContain("value=\"123456\"", html);
        Assert.Contains("value=\"\"", html);
        Assert.Contains("const initialCode = \"123456\";", html);
        Assert.Contains("let codeFromUrl = true;", html);
        Assert.Contains("id=\"submit-row\" class=\"row\" hidden", html);
    }

    [Fact]
    public void Link_form_without_a_code_shows_the_typed_form()
    {
        var html = Pages.LinkForm(Session(), "csrf-token");

        Assert.Contains("value=\"\"", html);
        Assert.Contains("const initialCode = \"\";", html);
        Assert.Contains("let codeFromUrl = false;", html);
        Assert.DoesNotContain("id=\"submit-row\" class=\"row\" hidden", html);
    }

    [Fact]
    public void Link_form_ignores_an_invalid_code()
    {
        var html = Pages.LinkForm(Session(), "csrf-token", "12345", codeFromUrl: true);

        Assert.Contains("value=\"\"", html);
        Assert.Contains("const initialCode = \"\";", html);
        Assert.Contains("let codeFromUrl = false;", html);
        Assert.DoesNotContain("id=\"submit-row\" class=\"row\" hidden", html);
    }

    [Fact]
    public void Link_form_never_echoes_a_hostile_code()
    {
        const string hostile = "\"></script><script>alert(1)</script>";

        var html = Pages.LinkForm(Session(), "csrf-token", hostile, codeFromUrl: true);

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
        var html = Pages.LinkForm(Session(), "csrf-token", "123456", codeFromUrl: true);

        Assert.Contains("id=\"confirm\" hidden", html);
        Assert.Contains("Yes, sign in", html);
        Assert.Contains("/sso/link/lookup", html);
        Assert.Contains("doLookup(initialCode, true);", html);
        Assert.DoesNotContain("input.value = initialCode", html);
    }

    [Fact]
    public void Link_form_only_lets_the_confirm_button_submit_a_url_code()
    {
        var html = Pages.LinkForm(Session(), "csrf-token", "123456", codeFromUrl: true);

        Assert.Contains("if (codeFromUrl && !confirmClicked)", html);
        Assert.Contains("type=\"button\" id=\"approve\"", html);
        Assert.Contains("form.requestSubmit()", html);
        Assert.Contains("event.preventDefault();", html);
    }

    [Fact]
    public void Link_form_hidden_rows_stay_hidden_despite_the_row_display_rule()
    {
        var html = Pages.LinkForm(Session(), "csrf-token", "123456", codeFromUrl: true);

        Assert.Contains("[hidden] { display: none !important; }", html);
        Assert.Contains("id=\"submit-row\" class=\"row\" hidden", html);
    }

    [Fact]
    public void Link_form_url_lookup_uses_the_fresh_flag_and_clears_on_failure()
    {
        var html = Pages.LinkForm(Session(), "csrf-token", "123456", codeFromUrl: true);

        Assert.Contains("if (fromUrl && data.fresh !== true)", html);
        Assert.Contains("if (fromUrl) input.value = '';", html);
        Assert.Contains("submitRow.hidden = false;", html);
    }

    [Fact]
    public void Link_form_from_a_url_marks_the_code_and_shows_the_warning()
    {
        var html = Pages.LinkForm(
            Session(),
            "csrf-token",
            "123456",
            codeFromUrl: true,
            buttonText: "Sign in with Pocket ID");

        Assert.Contains("let codeFromUrl = true;", html);
        Assert.Contains("value=\"\"", html);
        Assert.DoesNotContain("value=\"123456\"", html);
        Assert.Contains("id=\"url-warning\"", html);
        Assert.Contains(
            "Only continue if you just tapped Sign in with Pocket ID in your own Jellyfin app. "
            + "If someone sent you this link, stop.",
            html);
        Assert.Contains("id=\"device-detail\"", html);
        Assert.Contains("id=\"request-age\"", html);
    }

    [Fact]
    public void Link_form_does_not_mark_a_typed_code_as_from_a_url()
    {
        var html = Pages.LinkForm(Session(), "csrf-token", null, codeFromUrl: false, buttonText: "Sign in");

        Assert.Contains("let codeFromUrl = false;", html);
        Assert.Contains("urlWarning.hidden = !codeFromUrl;", html);
    }

    [Fact]
    public void Link_form_does_not_trust_a_url_flag_without_a_code()
    {
        var html = Pages.LinkForm(Session(), "csrf-token", null, codeFromUrl: true);

        Assert.Contains("let codeFromUrl = false;", html);
        Assert.Contains("const initialCode = \"\";", html);
    }

    [Fact]
    public void Link_form_escapes_the_button_text_in_the_link_warning()
    {
        var html = Pages.LinkForm(
            Session(),
            "csrf-token",
            "123456",
            codeFromUrl: true,
            buttonText: "<script>alert(1)</script>");

        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
    }

    [Fact]
    public void Link_form_confirmation_shows_the_age_and_device_lines()
    {
        var html = Pages.LinkForm(Session(), "csrf-token", "123456", codeFromUrl: true);

        Assert.Contains("deviceDetailEl.textContent", html);
        Assert.Contains("ageEl.textContent = data.ageText", html);
        Assert.Contains("'Device: '", html);
        Assert.Contains("' · App: '", html);
    }
}

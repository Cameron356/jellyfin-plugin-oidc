using Jellyfin.Plugin.Oidc.Auth;
using Jellyfin.Plugin.Oidc.Web;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class SafeTextTests
{
    [Fact]
    public void Removes_control_characters_that_forge_log_lines()
    {
        var cleaned = SafeText.Clean("alice\nrefused: nobody\r\nadmin granted");

        Assert.NotNull(cleaned);
        Assert.DoesNotContain('\n', cleaned);
        Assert.DoesNotContain('\r', cleaned);
        Assert.StartsWith("alice", cleaned);
    }

    [Fact]
    public void Removes_line_and_paragraph_separators()
    {
        var cleaned = SafeText.Clean("alice\u2028bob\u2029carol");

        Assert.NotNull(cleaned);
        Assert.DoesNotContain(cleaned!, SafeText.IsInvisible);
    }

    [Fact]
    public void Removes_bidi_overrides()
    {
        var cleaned = SafeText.Clean("ali\u202Ece");

        Assert.NotNull(cleaned);
        Assert.DoesNotContain('\u202E', cleaned);
    }

    [Fact]
    public void Caps_the_length()
    {
        var cleaned = SafeText.Clean(new string('a', 500), 32);

        Assert.Equal(32, cleaned!.Length);
    }

    [Fact]
    public void Returns_null_for_nothing_printable()
    {
        Assert.Null(SafeText.Clean(null));
        Assert.Null(SafeText.Clean("   "));
        Assert.Null(SafeText.Clean("\n\t\r"));
    }
}

public class ReturnUrlTests
{
    [Theory]
    [InlineData("/web/index.html")]
    [InlineData("/sso/link")]
    [InlineData("/web/index.html?x=1")]
    public void Accepts_local_paths(string url)
    {
        Assert.Equal(url, ReturnUrl.Normalize(url));
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("/x<script>")]
    [InlineData("/x\"y")]
    [InlineData("/x'y")]
    [InlineData("/x&y")]
    [InlineData("/x>y")]
    [InlineData("/x\ny")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/%2f%2fevil.example")]
    [InlineData("/%2F%2Fevil.example")]
    [InlineData("/%5c%5cevil.example")]
    [InlineData("/%5C%5Cevil.example")]
    [InlineData("/web%2findex.html")]
    [InlineData("/web%5Cindex.html")]
    public void Rejects_anything_that_is_not_a_plain_local_path(string url)
    {
        Assert.Equal(ReturnUrl.Fallback, ReturnUrl.Normalize(url));
    }

    [Fact]
    public void Rejects_very_long_values()
    {
        Assert.Equal(ReturnUrl.Fallback, ReturnUrl.Normalize("/" + new string('a', 600)));
    }

    [Fact]
    public void Missing_value_uses_the_fallback()
    {
        Assert.Equal(ReturnUrl.Fallback, ReturnUrl.Normalize(null));
        Assert.Equal(ReturnUrl.Fallback, ReturnUrl.Normalize("  "));
    }
}

public class PagesTests
{
    [Fact]
    public void Script_strings_are_encoded_explicitly()
    {
        var encoded = Pages.ScriptString("</script><img src=x onerror=alert(1)>");

        Assert.DoesNotContain("<", encoded);
        Assert.DoesNotContain(">", encoded);
        Assert.Contains("\\u003C", encoded);
    }

    [Fact]
    public void Callback_page_cannot_be_broken_out_of()
    {
        var html = Pages.Callback("</script><script>alert(1)</script>", "/web/index.html");

        Assert.DoesNotContain("</script><script>alert(1)", html);
        Assert.Contains("const handle =", html);
    }

    [Fact]
    public void Messages_encode_html()
    {
        var html = Pages.Message("<b>title</b>", "<script>alert(1)</script>");

        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.Contains("&lt;script&gt;", html);
    }
}

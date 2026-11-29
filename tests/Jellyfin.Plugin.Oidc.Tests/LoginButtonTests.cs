using Jellyfin.Plugin.Oidc.Web;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class LoginButtonTests
{
    private const string Page = "<!doctype html><html><body><div id=\"loginPage\"></div></body></html>";

    [Fact]
    public void Registration_uses_the_literal_file_name_File_Transformation_keys_on()
    {
        // File Transformation 3.0.x stores registrations in a dictionary keyed
        // by the pattern string. A request runs the list under the exact path
        // and only falls back to regex keys when there is no exact entry. Any
        // other plugin registering "index.html" (Media Bar, Plugin Pages, Home
        // Screen Sections do) therefore hides a regex registration for the same
        // page. The live server had exactly that: the regex was registered and
        // logged, and the callback was never called.
        Assert.Equal("index.html", LoginButton.FileNamePattern);
        Assert.DoesNotContain("^", LoginButton.FileNamePattern);
        Assert.DoesNotContain("\\", LoginButton.FileNamePattern);
    }

    [Fact]
    public void Inject_adds_the_script_before_the_body_end()
    {
        var result = LoginButton.Inject(Page, true);

        Assert.Contains(LoginButton.ScriptTag, result);
        Assert.True(result.IndexOf(LoginButton.ScriptTag, System.StringComparison.Ordinal)
            < result.IndexOf("</body>", System.StringComparison.Ordinal));
    }

    [Fact]
    public void Inject_is_idempotent()
    {
        var once = LoginButton.Inject(Page, true);
        var twice = LoginButton.Inject(once, true);

        Assert.Equal(once, twice);
        Assert.Equal(1, CountOccurrences(twice, "/sso/login.js"));
    }

    [Fact]
    public void Inject_recognises_an_existing_tag_whatever_the_spacing()
    {
        var existing = "<html><body><script defer src=\"/sso/login.js\"></script></body></html>";

        Assert.Equal(existing, LoginButton.Inject(existing, true));
    }

    [Fact]
    public void Inject_handles_an_upper_case_body_tag()
    {
        var result = LoginButton.Inject("<html><BODY></BODY></html>", true);

        Assert.Contains(LoginButton.ScriptTag, result);
    }

    [Fact]
    public void Inject_leaves_a_page_without_a_body_tag_alone()
    {
        const string fragment = "<div>not a whole page</div>";

        Assert.Equal(fragment, LoginButton.Inject(fragment, true));
    }

    [Fact]
    public void Inject_does_nothing_when_disabled()
    {
        Assert.Equal(Page, LoginButton.Inject(Page, false));
    }

    [Fact]
    public void Inject_handles_null_and_empty()
    {
        Assert.Equal(string.Empty, LoginButton.Inject(null, true));
        Assert.Equal(string.Empty, LoginButton.Inject(string.Empty, true));
        Assert.Equal(string.Empty, LoginButton.Inject(null, false));
    }

    [Fact]
    public void Inject_preserves_the_page_contents()
    {
        var result = LoginButton.Inject(Page, true);

        Assert.StartsWith("<!doctype html><html><body><div id=\"loginPage\"></div>", result);
        Assert.EndsWith("</body></html>", result);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, System.StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }
}

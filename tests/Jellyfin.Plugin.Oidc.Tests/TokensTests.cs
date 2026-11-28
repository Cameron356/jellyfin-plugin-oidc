using Jellyfin.Plugin.Oidc.Auth;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class TokensTests
{
    [Fact]
    public void Fixed_time_compare_accepts_equal_values()
    {
        Assert.True(Tokens.FixedTimeEquals("the-same-handle", "the-same-handle"));
    }

    [Fact]
    public void Fixed_time_compare_rejects_different_values()
    {
        Assert.False(Tokens.FixedTimeEquals("handle-one", "handle-two"));
        Assert.False(Tokens.FixedTimeEquals("handle", "handle-longer"));
        Assert.False(Tokens.FixedTimeEquals(string.Empty, "handle"));
    }

    [Fact]
    public void Fixed_time_compare_rejects_missing_values()
    {
        Assert.False(Tokens.FixedTimeEquals(null, "handle"));
        Assert.False(Tokens.FixedTimeEquals("handle", null));
        Assert.False(Tokens.FixedTimeEquals(null, null));
    }

    [Fact]
    public void Random_values_are_url_safe_and_distinct()
    {
        var first = Tokens.Random(32);
        var second = Tokens.Random(32);

        Assert.NotEqual(first, second);
        Assert.DoesNotContain('+', first);
        Assert.DoesNotContain('/', first);
        Assert.DoesNotContain('=', first);
    }
}

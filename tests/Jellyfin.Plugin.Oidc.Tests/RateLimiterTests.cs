using System;
using Jellyfin.Plugin.Oidc.Auth;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class RateLimiterTests
{
    [Fact]
    public void Allows_up_to_the_limit_then_blocks()
    {
        var now = DateTimeOffset.UnixEpoch;
        var limiter = new RateLimiter(3, TimeSpan.FromMinutes(10), () => now);

        Assert.True(limiter.TryAcquire("alice"));
        Assert.True(limiter.TryAcquire("alice"));
        Assert.True(limiter.TryAcquire("alice"));
        Assert.False(limiter.TryAcquire("alice"));
    }

    [Fact]
    public void Window_slides()
    {
        var now = DateTimeOffset.UnixEpoch;
        var limiter = new RateLimiter(2, TimeSpan.FromMinutes(1), () => now);

        Assert.True(limiter.TryAcquire("alice"));
        Assert.True(limiter.TryAcquire("alice"));
        Assert.False(limiter.TryAcquire("alice"));

        now = now.AddSeconds(61);
        Assert.True(limiter.TryAcquire("alice"));
    }

    [Fact]
    public void Keys_are_independent()
    {
        var now = DateTimeOffset.UnixEpoch;
        var limiter = new RateLimiter(1, TimeSpan.FromMinutes(1), () => now);

        Assert.True(limiter.TryAcquire("alice"));
        Assert.False(limiter.TryAcquire("alice"));
        Assert.True(limiter.TryAcquire("bob"));
    }

    [Fact]
    public void Count_reflects_the_current_window()
    {
        var now = DateTimeOffset.UnixEpoch;
        var limiter = new RateLimiter(5, TimeSpan.FromMinutes(1), () => now);

        limiter.TryAcquire("alice");
        limiter.TryAcquire("alice");
        Assert.Equal(2, limiter.Count("alice"));

        now = now.AddMinutes(2);
        Assert.Equal(0, limiter.Count("alice"));
    }
}

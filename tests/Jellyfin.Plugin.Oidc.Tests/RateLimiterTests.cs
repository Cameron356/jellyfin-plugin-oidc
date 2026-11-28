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

    [Fact]
    public void Idle_keys_are_swept_out()
    {
        var now = DateTimeOffset.UnixEpoch;
        var limiter = new RateLimiter(1, TimeSpan.FromMinutes(1), () => now);

        for (var i = 0; i < 50; i++)
        {
            Assert.True(limiter.TryAcquire("ip-" + i));
        }

        Assert.Equal(50, limiter.KeyCount);

        // Still inside the window: nothing may be dropped.
        Assert.Equal(0, limiter.Sweep());
        Assert.Equal(50, limiter.KeyCount);

        now = now.AddMinutes(2);
        Assert.Equal(50, limiter.Sweep());
        Assert.Equal(0, limiter.KeyCount);
    }

    [Fact]
    public void Active_keys_are_not_swept()
    {
        var now = DateTimeOffset.UnixEpoch;
        var limiter = new RateLimiter(3, TimeSpan.FromMinutes(5), () => now);

        Assert.True(limiter.TryAcquire("alice"));
        now = now.AddMinutes(4);
        Assert.True(limiter.TryAcquire("alice"));

        Assert.Equal(0, limiter.Sweep());
        Assert.Equal(1, limiter.KeyCount);
    }

    [Fact]
    public void Many_keys_do_not_grow_without_bound()
    {
        var now = DateTimeOffset.UnixEpoch;
        var limiter = new RateLimiter(1, TimeSpan.FromMinutes(1), () => now);

        for (var i = 0; i < 1000; i++)
        {
            limiter.TryAcquire("ip-" + i);
            now = now.AddSeconds(2);
        }

        // The automatic sweep keeps the dictionary close to one window's worth
        // of keys instead of growing with every key ever seen.
        Assert.True(limiter.KeyCount < 200, "keys: " + limiter.KeyCount);
    }

    [Fact]
    public void Sweep_keeps_newer_hits_after_the_oldest_expires()
    {
        // Regression: the sweep must not throw away live hits just because the
        // oldest hit in the queue has left the window. Dropping the key would
        // reset the attacker's budget early.
        var now = DateTimeOffset.UnixEpoch;
        var limiter = new RateLimiter(3, TimeSpan.FromMinutes(10), () => now);

        Assert.True(limiter.TryAcquire("attacker"));
        now = now.AddMinutes(9);
        Assert.True(limiter.TryAcquire("attacker"));

        now = now.AddMinutes(1.5);
        Assert.Equal(0, limiter.Sweep());
        Assert.Equal(1, limiter.KeyCount);
        Assert.Equal(1, limiter.Count("attacker"));

        Assert.True(limiter.TryAcquire("attacker"));
        Assert.True(limiter.TryAcquire("attacker"));
        Assert.False(limiter.TryAcquire("attacker"));
    }

    [Fact]
    public void A_key_is_removed_once_all_of_its_hits_expire()
    {
        var now = DateTimeOffset.UnixEpoch;
        var limiter = new RateLimiter(3, TimeSpan.FromMinutes(10), () => now);

        Assert.True(limiter.TryAcquire("attacker"));
        now = now.AddMinutes(9);
        Assert.True(limiter.TryAcquire("attacker"));

        now = now.AddMinutes(11);
        Assert.Equal(1, limiter.Sweep());
        Assert.Equal(0, limiter.KeyCount);
    }
}

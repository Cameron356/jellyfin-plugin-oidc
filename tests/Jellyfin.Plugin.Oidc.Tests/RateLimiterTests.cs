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

    [Fact]
    public void Live_keys_have_a_hard_cap_and_the_oldest_is_dropped()
    {
        var now = DateTimeOffset.UnixEpoch;
        var limiter = new RateLimiter(1, TimeSpan.FromMinutes(10), () => now, maxKeys: 3);

        for (var i = 0; i < 10; i++)
        {
            now = now.AddSeconds(1);
            Assert.True(limiter.TryAcquire("ip-" + i));
        }

        // The dictionary never grows past the ceiling, even though every key is
        // still inside the window and none is eligible for the sweep.
        Assert.Equal(3, limiter.KeyCount);

        // The most recent keys survived; the oldest ones were dropped.
        Assert.Equal(0, limiter.Count("ip-0"));
        Assert.Equal(0, limiter.Count("ip-6"));
        Assert.Equal(1, limiter.Count("ip-7"));
        Assert.Equal(1, limiter.Count("ip-9"));
    }

    [Fact]
    public void A_dropped_key_starts_with_a_fresh_budget()
    {
        var now = DateTimeOffset.UnixEpoch;
        var limiter = new RateLimiter(1, TimeSpan.FromMinutes(10), () => now, maxKeys: 2);

        Assert.True(limiter.TryAcquire("old"));
        Assert.False(limiter.TryAcquire("old"));

        // Two new distinct keys push "old" out of the capped dictionary.
        Assert.True(limiter.TryAcquire("one"));
        Assert.True(limiter.TryAcquire("two"));
        Assert.Equal(2, limiter.KeyCount);
        Assert.Equal(0, limiter.Count("old"));

        // Coming back is a new key, so the budget starts again. This is the
        // documented trade-off of a bounded table under a distributed flood.
        Assert.True(limiter.TryAcquire("old"));
        Assert.Equal(2, limiter.KeyCount);
    }

    [Fact]
    public void The_hard_cap_leaves_room_for_the_sweep()
    {
        var now = DateTimeOffset.UnixEpoch;
        var limiter = new RateLimiter(1, TimeSpan.FromMinutes(1), () => now, maxKeys: 5);

        for (var i = 0; i < 20; i++)
        {
            limiter.TryAcquire("ip-" + i);
        }

        Assert.Equal(5, limiter.KeyCount);

        now = now.AddMinutes(2);
        Assert.Equal(5, limiter.Sweep());
        Assert.Equal(0, limiter.KeyCount);

        // The ordering table was cleaned up with the hits, so the next keys fit.
        for (var i = 0; i < 5; i++)
        {
            Assert.True(limiter.TryAcquire("later-" + i));
        }

        Assert.Equal(5, limiter.KeyCount);
    }

    [Fact]
    public void The_key_cap_must_be_positive()
    {
        Assert.Throws<System.ArgumentOutOfRangeException>(
            () => new RateLimiter(1, TimeSpan.FromMinutes(1), maxKeys: 0));
    }
}

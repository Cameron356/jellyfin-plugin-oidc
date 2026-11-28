using System;
using Jellyfin.Plugin.Oidc.Auth;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class QuickConnectInspectorTests
{
    private static readonly DateTime Now = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(0, "Requested just now")]
    [InlineData(4, "Requested just now")]
    [InlineData(5, "Requested 5 seconds ago")]
    [InlineData(59, "Requested 59 seconds ago")]
    [InlineData(60, "Requested 1 minute ago")]
    [InlineData(119, "Requested 1 minute ago")]
    [InlineData(120, "Requested 2 minutes ago")]
    [InlineData(179, "Requested 2 minutes ago")]
    [InlineData(180, "Requested 3 minutes ago")]
    [InlineData(181, "Requested 3 minutes ago")]
    [InlineData(599, "Requested 9 minutes ago")]
    public void Age_is_formatted_in_seconds_and_minutes(int ageSeconds, string expected)
    {
        var (seconds, text) = QuickConnectInspector.DescribeAge(Now.AddSeconds(-ageSeconds), Now);

        Assert.Equal(ageSeconds, seconds);
        Assert.Equal(expected, text);
    }

    [Fact]
    public void A_missing_creation_time_is_unknown()
    {
        var (seconds, text) = QuickConnectInspector.DescribeAge(default, Now);

        Assert.Null(seconds);
        Assert.Contains("unknown", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_request_from_the_future_by_more_than_a_minute_is_unknown()
    {
        var (seconds, text) = QuickConnectInspector.DescribeAge(Now.AddSeconds(61), Now);

        Assert.Null(seconds);
        Assert.Contains("unknown", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_small_clock_skew_reads_as_just_now()
    {
        var (seconds, text) = QuickConnectInspector.DescribeAge(Now.AddSeconds(30), Now);

        Assert.Equal(0, seconds);
        Assert.Equal("Requested just now", text);
    }

    [Fact]
    public void An_unspecified_kind_is_treated_as_utc()
    {
        var unspecified = new DateTime(2026, 11, 28, 11, 59, 0, DateTimeKind.Unspecified);

        var (seconds, _) = QuickConnectInspector.DescribeAge(unspecified, Now);

        Assert.Equal(60, seconds);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(179, true)]
    [InlineData(180, true)]
    [InlineData(181, false)]
    [InlineData(600, false)]
    public void Freshness_uses_the_three_minute_limit(int ageSeconds, bool expected)
    {
        var fresh = QuickConnectInspector.IsFresh(
            Now.AddSeconds(-ageSeconds),
            Now,
            QuickConnectInspector.UrlCodeMaxAge);

        Assert.Equal(expected, fresh);
    }

    [Fact]
    public void Unknown_and_future_ages_are_not_fresh()
    {
        Assert.False(QuickConnectInspector.IsFresh(default, Now, QuickConnectInspector.UrlCodeMaxAge));
        Assert.False(QuickConnectInspector.IsFresh(Now.AddMinutes(5), Now, QuickConnectInspector.UrlCodeMaxAge));
    }

    [Fact]
    public void The_url_code_limit_is_three_minutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(3), QuickConnectInspector.UrlCodeMaxAge);
    }
}

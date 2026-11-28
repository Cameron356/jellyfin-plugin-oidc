using System.Security.Claims;
using Jellyfin.Plugin.Oidc.Auth;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class ClaimsReaderTests
{
    private static ClaimsPrincipal Principal(params Claim[] claims) =>
        new(new ClaimsIdentity(claims, "test"));

    [Fact]
    public void Reads_a_single_group()
    {
        var groups = ClaimsReader.GetGroups(
            Principal(new Claim("groups", "media-users")),
            "groups");

        Assert.Equal(new[] { "media-users" }, groups);
    }

    [Fact]
    public void Reads_repeated_group_claims()
    {
        var groups = ClaimsReader.GetGroups(
            Principal(new Claim("groups", "media-users"), new Claim("groups", "admins")),
            "groups");

        Assert.Equal(2, groups.Count);
        Assert.Contains("media-users", groups);
        Assert.Contains("admins", groups);
    }

    [Fact]
    public void Reads_a_json_array_group_claim()
    {
        var groups = ClaimsReader.GetGroups(
            Principal(new Claim("groups", "[\"family\",\"friends\"]")),
            "groups");

        Assert.Equal(2, groups.Count);
        Assert.Contains("friends", groups);
    }

    [Fact]
    public void Deduplicates_groups()
    {
        var groups = ClaimsReader.GetGroups(
            Principal(new Claim("groups", "media-users"), new Claim("groups", "MEDIA-USERS")),
            "groups");

        Assert.Single(groups);
    }

    [Fact]
    public void Reads_email_verified()
    {
        Assert.True(ClaimsReader.GetBoolean(Principal(new Claim("email_verified", "true")), "email_verified"));
        Assert.False(ClaimsReader.GetBoolean(Principal(new Claim("email_verified", "false")), "email_verified"));
        Assert.Null(ClaimsReader.GetBoolean(Principal(), "email_verified"));
        Assert.Null(ClaimsReader.GetBoolean(Principal(new Claim("email_verified", "nonsense")), "email_verified"));
    }

    [Fact]
    public void Reads_username_and_ignores_blank_values()
    {
        var principal = Principal(new Claim("preferred_username", " "), new Claim("preferred_username", "alice"));

        Assert.Equal("alice", ClaimsReader.GetString(principal, "preferred_username"));
    }

    [Fact]
    public void Missing_claim_returns_null()
    {
        Assert.Null(ClaimsReader.GetString(Principal(), "preferred_username"));
    }
}

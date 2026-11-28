using System;
using System.Collections.Generic;
using Jellyfin.Plugin.Oidc.Auth;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class SignInPolicyTests
{
    private static readonly string[] Allowed = { "media-users" };
    private static readonly string[] Admins = { "admins" };

    private static PolicyRequest Request(
        string? username = "alice",
        string[]? groups = null,
        bool? emailVerified = true,
        string[]? allowed = null,
        string[]? admins = null,
        bool allowCreate = false,
        ExistingUser? existing = null,
        bool exists = true) =>
        new(
            username,
            groups ?? new[] { "media-users" },
            emailVerified,
            allowed ?? Allowed,
            admins ?? Admins,
            allowCreate,
            exists ? existing ?? new ExistingUser(username ?? "alice", false, false) : null);

    [Fact]
    public void Allows_user_in_allowed_group()
    {
        var decision = SignInPolicy.Evaluate(Request());

        Assert.True(decision.Allowed);
        Assert.Equal(RefusalReason.None, decision.Reason);
        Assert.False(decision.CreateUser);
    }

    [Fact]
    public void Refuses_when_no_allowed_groups_are_configured()
    {
        var decision = SignInPolicy.Evaluate(Request(allowed: Array.Empty<string>()));

        Assert.False(decision.Allowed);
        Assert.Equal(RefusalReason.NoAllowedGroupsConfigured, decision.Reason);
    }

    [Fact]
    public void Refuses_user_outside_allowed_group()
    {
        var decision = SignInPolicy.Evaluate(Request(groups: new[] { "outsiders" }));

        Assert.False(decision.Allowed);
        Assert.Equal(RefusalReason.NotInAllowedGroup, decision.Reason);
    }

    [Fact]
    public void Refuses_unknown_user_when_creation_is_off()
    {
        var decision = SignInPolicy.Evaluate(Request(exists: false));

        Assert.False(decision.Allowed);
        Assert.Equal(RefusalReason.UserNotFound, decision.Reason);
        Assert.False(decision.CreateUser);
    }

    [Fact]
    public void Creates_unknown_user_when_creation_is_on()
    {
        var decision = SignInPolicy.Evaluate(Request(exists: false, allowCreate: true));

        Assert.True(decision.Allowed);
        Assert.True(decision.CreateUser);
        Assert.False(decision.GrantAdmin);
    }

    [Fact]
    public void Refuses_disabled_user_even_when_creation_is_on()
    {
        var decision = SignInPolicy.Evaluate(Request(
            existing: new ExistingUser("alice", true, false),
            allowCreate: true));

        Assert.False(decision.Allowed);
        Assert.Equal(RefusalReason.UserDisabled, decision.Reason);
    }

    [Fact]
    public void Refuses_when_email_is_not_verified()
    {
        var decision = SignInPolicy.Evaluate(Request(emailVerified: false));

        Assert.False(decision.Allowed);
        Assert.Equal(RefusalReason.EmailNotVerified, decision.Reason);
    }

    [Fact]
    public void Allows_when_email_verified_claim_is_absent()
    {
        var decision = SignInPolicy.Evaluate(Request(emailVerified: null));

        Assert.True(decision.Allowed);
    }

    [Fact]
    public void Grants_admin_for_admin_group_member()
    {
        var decision = SignInPolicy.Evaluate(Request(groups: new[] { "media-users", "admins" }));

        Assert.True(decision.Allowed);
        Assert.True(decision.GrantAdmin);
    }

    [Fact]
    public void Does_not_grant_admin_for_normal_user()
    {
        var decision = SignInPolicy.Evaluate(Request(groups: new[] { "media-users" }));

        Assert.True(decision.Allowed);
        Assert.False(decision.GrantAdmin);
    }

    [Fact]
    public void Admin_group_does_not_bypass_the_allowed_group_check()
    {
        var decision = SignInPolicy.Evaluate(Request(groups: new[] { "admins" }));

        Assert.False(decision.Allowed);
        Assert.Equal(RefusalReason.NotInAllowedGroup, decision.Reason);
        Assert.False(decision.GrantAdmin);
    }

    [Fact]
    public void Refuses_missing_username()
    {
        var decision = SignInPolicy.Evaluate(Request(username: "  ", exists: false));

        Assert.False(decision.Allowed);
        Assert.Equal(RefusalReason.MissingUsername, decision.Reason);
    }

    [Fact]
    public void Group_matching_is_case_insensitive()
    {
        var decision = SignInPolicy.Evaluate(Request(
            groups: new[] { "MEDIA-USERS" },
            allowed: new[] { "media-users" },
            admins: new[] { "Admins" }));

        Assert.True(decision.Allowed);
        Assert.False(decision.GrantAdmin);
    }

    [Fact]
    public void Existing_admin_is_not_demoted_by_the_decision()
    {
        // The decision simply does not grant admin; the caller never clears it.
        var decision = SignInPolicy.Evaluate(Request(
            groups: new[] { "media-users" },
            existing: new ExistingUser("alice", false, true)));

        Assert.True(decision.Allowed);
        Assert.False(decision.GrantAdmin);
    }
}

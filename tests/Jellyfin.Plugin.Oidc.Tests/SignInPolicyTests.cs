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
        string? subject = "sub-alice",
        string[]? groups = null,
        bool? emailVerified = true,
        bool requireVerifiedEmail = true,
        string[]? allowed = null,
        string[]? admins = null,
        bool allowCreate = false,
        FirstSignInMode mode = FirstSignInMode.TrustUsername,
        IdentityLinkState link = IdentityLinkState.FirstSignIn,
        ExistingUser? existing = null,
        bool exists = true) => new()
        {
            Username = username,
            Subject = subject,
            Groups = groups ?? new[] { "media-users" },
            EmailVerified = emailVerified,
            RequireVerifiedEmail = requireVerifiedEmail,
            AllowedGroups = allowed ?? Allowed,
            AdminGroups = admins ?? Admins,
            AllowCreateUsers = allowCreate,
            FirstSignInMode = mode,
            Link = link,
            ExistingUser = exists ? existing ?? new ExistingUser(username ?? "alice", false, false) : null,
        };

    [Fact]
    public void Allows_user_in_allowed_group()
    {
        var decision = SignInPolicy.Evaluate(Request());

        Assert.True(decision.Allowed);
        Assert.Equal(RefusalReason.None, decision.Reason);
        Assert.False(decision.CreateUser);
        Assert.True(decision.LinkIdentity);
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
        Assert.True(decision.LinkIdentity);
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
    public void Refuses_when_email_verified_claim_is_missing_by_default()
    {
        var decision = SignInPolicy.Evaluate(Request(emailVerified: null));

        Assert.False(decision.Allowed);
        Assert.Equal(RefusalReason.EmailVerificationMissing, decision.Reason);
    }

    [Fact]
    public void Allows_missing_email_verified_when_the_setting_is_off()
    {
        var decision = SignInPolicy.Evaluate(Request(emailVerified: null, requireVerifiedEmail: false));

        Assert.True(decision.Allowed);
    }

    [Fact]
    public void Still_refuses_a_false_email_verified_when_the_setting_is_off()
    {
        var decision = SignInPolicy.Evaluate(Request(emailVerified: false, requireVerifiedEmail: false));

        Assert.False(decision.Allowed);
        Assert.Equal(RefusalReason.EmailNotVerified, decision.Reason);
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
    public void Refuses_missing_subject()
    {
        var decision = SignInPolicy.Evaluate(Request(subject: null));

        Assert.False(decision.Allowed);
        Assert.Equal(RefusalReason.MissingSubject, decision.Reason);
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
            existing: new ExistingUser("alice", false, true),
            link: IdentityLinkState.Linked));

        Assert.True(decision.Allowed);
        Assert.False(decision.GrantAdmin);
    }

    [Fact]
    public void Newly_created_user_is_never_granted_admin()
    {
        // Account creation plus an admin group must not make a fresh account an
        // administrator in the same request.
        var decision = SignInPolicy.Evaluate(Request(
            groups: new[] { "media-users", "admins" },
            allowCreate: true,
            exists: false));

        Assert.True(decision.Allowed);
        Assert.True(decision.CreateUser);
        Assert.False(decision.GrantAdmin);
    }

    [Fact]
    public void Refuses_first_link_to_an_existing_administrator_without_an_admin_group()
    {
        // The rename attack: a fresh identity claims the username of an admin.
        var decision = SignInPolicy.Evaluate(Request(
            username: "boss",
            groups: new[] { "media-users" },
            existing: new ExistingUser("boss", false, true)));

        Assert.False(decision.Allowed);
        Assert.Equal(RefusalReason.FirstLinkToAdministrator, decision.Reason);
        Assert.False(decision.LinkIdentity);
    }

    [Fact]
    public void Allows_first_link_to_an_existing_administrator_from_an_admin_group()
    {
        var decision = SignInPolicy.Evaluate(Request(
            username: "boss",
            groups: new[] { "media-users", "admins" },
            existing: new ExistingUser("boss", false, true)));

        Assert.True(decision.Allowed);
        Assert.True(decision.GrantAdmin);
        Assert.True(decision.LinkIdentity);
    }

    [Fact]
    public void Linked_administrator_signs_in_without_an_admin_group()
    {
        // An established link keeps its account (and its existing flag).
        var decision = SignInPolicy.Evaluate(Request(
            username: "boss",
            groups: new[] { "media-users" },
            link: IdentityLinkState.Linked,
            existing: new ExistingUser("boss", false, true)));

        Assert.True(decision.Allowed);
        Assert.False(decision.GrantAdmin);
        Assert.False(decision.LinkIdentity);
    }

    [Fact]
    public void Linked_sign_in_ignores_the_username_claim()
    {
        // The provider account was renamed; the link still points at alice.
        var decision = SignInPolicy.Evaluate(Request(
            username: "somebody-else",
            link: IdentityLinkState.Linked,
            existing: new ExistingUser("alice", false, false)));

        Assert.True(decision.Allowed);
        Assert.False(decision.LinkIdentity);
    }

    [Fact]
    public void Linked_sign_in_does_not_require_a_username_claim()
    {
        var decision = SignInPolicy.Evaluate(Request(
            username: null,
            link: IdentityLinkState.Linked,
            existing: new ExistingUser("alice", false, false)));

        Assert.True(decision.Allowed);
    }

    [Fact]
    public void Refuses_when_the_username_match_belongs_to_another_subject()
    {
        var decision = SignInPolicy.Evaluate(Request(
            username: "alice",
            link: IdentityLinkState.UsernameLinkedElsewhere,
            existing: new ExistingUser("alice", false, false)));

        Assert.False(decision.Allowed);
        Assert.Equal(RefusalReason.UsernameLinkedToAnotherAccount, decision.Reason);
        Assert.False(decision.LinkIdentity);
    }

    [Fact]
    public void Refuses_when_the_linked_user_was_deleted()
    {
        var decision = SignInPolicy.Evaluate(Request(
            link: IdentityLinkState.LinkedUserMissing,
            exists: false));

        Assert.False(decision.Allowed);
        Assert.Equal(RefusalReason.LinkedUserMissing, decision.Reason);
    }

    // ------------------------------------------------------- admin approval mode

    [Fact]
    public void Approval_mode_makes_an_unlinked_identity_pending()
    {
        var decision = SignInPolicy.Evaluate(Request(mode: FirstSignInMode.AdminApproval));

        Assert.False(decision.Allowed);
        Assert.True(decision.PendingApproval);
        Assert.Equal(RefusalReason.None, decision.Reason);
        Assert.False(decision.LinkIdentity);
        Assert.False(decision.CreateUser);
        Assert.False(decision.GrantAdmin);
    }

    [Fact]
    public void Approval_mode_never_auto_links_an_administrator()
    {
        // The rename attack on an admin account only creates a request; an
        // administrator must approve it explicitly.
        var decision = SignInPolicy.Evaluate(Request(
            username: "boss",
            mode: FirstSignInMode.AdminApproval,
            existing: new ExistingUser("boss", false, true)));

        Assert.False(decision.Allowed);
        Assert.True(decision.PendingApproval);
        Assert.False(decision.LinkIdentity);
    }

    [Fact]
    public void Approval_mode_still_refuses_a_wrong_group()
    {
        var decision = SignInPolicy.Evaluate(Request(
            groups: new[] { "outsiders" },
            mode: FirstSignInMode.AdminApproval));

        Assert.False(decision.Allowed);
        Assert.False(decision.PendingApproval);
        Assert.Equal(RefusalReason.NotInAllowedGroup, decision.Reason);
    }

    [Fact]
    public void Approval_mode_still_refuses_a_disabled_user()
    {
        var decision = SignInPolicy.Evaluate(Request(
            mode: FirstSignInMode.AdminApproval,
            existing: new ExistingUser("alice", true, false)));

        Assert.False(decision.Allowed);
        Assert.False(decision.PendingApproval);
        Assert.Equal(RefusalReason.UserDisabled, decision.Reason);
    }

    [Fact]
    public void Approval_mode_still_refuses_an_unknown_user_when_creation_is_off()
    {
        var decision = SignInPolicy.Evaluate(Request(
            mode: FirstSignInMode.AdminApproval,
            exists: false));

        Assert.False(decision.Allowed);
        Assert.False(decision.PendingApproval);
        Assert.Equal(RefusalReason.UserNotFound, decision.Reason);
    }

    [Fact]
    public void Approval_mode_makes_a_new_username_pending_when_creation_is_on()
    {
        var decision = SignInPolicy.Evaluate(Request(
            mode: FirstSignInMode.AdminApproval,
            allowCreate: true,
            exists: false));

        Assert.False(decision.Allowed);
        Assert.True(decision.PendingApproval);
        Assert.False(decision.CreateUser);
        Assert.False(decision.LinkIdentity);
    }

    [Fact]
    public void Approval_mode_still_refuses_an_unverified_email()
    {
        var decision = SignInPolicy.Evaluate(Request(
            emailVerified: false,
            mode: FirstSignInMode.AdminApproval));

        Assert.False(decision.Allowed);
        Assert.False(decision.PendingApproval);
        Assert.Equal(RefusalReason.EmailNotVerified, decision.Reason);
    }

    [Fact]
    public void Approval_mode_still_refuses_a_username_linked_to_another_identity()
    {
        var decision = SignInPolicy.Evaluate(Request(
            mode: FirstSignInMode.AdminApproval,
            link: IdentityLinkState.UsernameLinkedElsewhere));

        Assert.False(decision.Allowed);
        Assert.False(decision.PendingApproval);
        Assert.Equal(RefusalReason.UsernameLinkedToAnotherAccount, decision.Reason);
    }

    [Fact]
    public void Approval_mode_lets_a_linked_user_sign_in_normally()
    {
        var decision = SignInPolicy.Evaluate(Request(
            mode: FirstSignInMode.AdminApproval,
            link: IdentityLinkState.Linked,
            existing: new ExistingUser("alice", false, false)));

        Assert.True(decision.Allowed);
        Assert.False(decision.PendingApproval);
        Assert.False(decision.LinkIdentity);
    }

    [Fact]
    public void Approval_mode_grants_admin_to_a_linked_admin_group_member()
    {
        var decision = SignInPolicy.Evaluate(Request(
            groups: new[] { "media-users", "admins" },
            mode: FirstSignInMode.AdminApproval,
            link: IdentityLinkState.Linked,
            existing: new ExistingUser("carol", false, false)));

        Assert.True(decision.Allowed);
        Assert.True(decision.GrantAdmin);
    }

    [Fact]
    public void Approval_mode_refuses_when_the_linked_user_was_deleted()
    {
        var decision = SignInPolicy.Evaluate(Request(
            mode: FirstSignInMode.AdminApproval,
            link: IdentityLinkState.LinkedUserMissing,
            exists: false));

        Assert.False(decision.Allowed);
        Assert.False(decision.PendingApproval);
        Assert.Equal(RefusalReason.LinkedUserMissing, decision.Reason);
    }
}

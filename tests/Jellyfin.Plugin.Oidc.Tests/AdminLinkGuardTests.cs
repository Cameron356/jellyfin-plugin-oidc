using Jellyfin.Plugin.Oidc.Auth;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class AdminLinkGuardTests
{
    [Fact]
    public void An_approval_may_target_an_administrator_when_a_group_overlaps()
    {
        Assert.True(AdminLinkGuard.ApprovalMayTargetAdministrator(
            new[] { "media-users", "admins" },
            new[] { "admins" }));
    }

    [Fact]
    public void Group_comparison_is_case_insensitive_and_ignores_whitespace()
    {
        Assert.True(AdminLinkGuard.ApprovalMayTargetAdministrator(
            new[] { " Media-Users ", "ADMINS " },
            new[] { "admins" }));
    }

    [Fact]
    public void An_approval_may_not_target_an_administrator_without_an_admin_group()
    {
        Assert.False(AdminLinkGuard.ApprovalMayTargetAdministrator(
            new[] { "media-users" },
            new[] { "admins" }));
    }

    [Fact]
    public void Empty_request_groups_never_allow_an_administrator()
    {
        Assert.False(AdminLinkGuard.ApprovalMayTargetAdministrator(
            new string[0],
            new[] { "admins" }));
        Assert.False(AdminLinkGuard.ApprovalMayTargetAdministrator(null, new[] { "admins" }));
    }

    [Fact]
    public void Empty_admin_groups_never_allow_an_administrator()
    {
        Assert.False(AdminLinkGuard.ApprovalMayTargetAdministrator(
            new[] { "media-users", "admins" },
            new string[0]));
        Assert.False(AdminLinkGuard.ApprovalMayTargetAdministrator(new[] { "admins" }, null));
    }

    [Fact]
    public void A_direct_link_needs_an_explicit_confirmation_for_an_administrator()
    {
        Assert.False(AdminLinkGuard.DirectLinkMayTargetAdministrator(false));
        Assert.True(AdminLinkGuard.DirectLinkMayTargetAdministrator(true));
    }
}

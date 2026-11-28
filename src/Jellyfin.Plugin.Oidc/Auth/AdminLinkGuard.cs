using System.Collections.Generic;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// Extra guards for linking provider identities to an existing Jellyfin
/// administrator account from the admin page. They mirror the first-link guard
/// in <see cref="SignInPolicy"/>: administrator access must never be handed out
/// by an approval or a direct link unless the person is really an administrator
/// at the provider (or an administrator explicitly confirmed the direct link,
/// where no provider groups are available).
/// </summary>
public static class AdminLinkGuard
{
    /// <summary>The refusal reason for an approval onto an administrator without an admin group.</summary>
    public const string AdministratorNeedsAdminGroup = "administrator-needs-admin-group";

    /// <summary>The refusal reason for a direct link onto an administrator without confirmation.</summary>
    public const string AdministratorConfirmationRequired = "administrator-confirmation-required";

    /// <summary>
    /// Checks whether a pending sign-in may be linked to an administrator
    /// account: the provider groups on the request must overlap the configured
    /// administrator groups. Group names are compared case-insensitively, like
    /// everywhere else.
    /// </summary>
    /// <param name="subjectGroups">The groups recorded on the pending request.</param>
    /// <param name="administratorGroups">The configured administrator groups.</param>
    /// <returns>True when an administrator account may be chosen.</returns>
    public static bool ApprovalMayTargetAdministrator(
        IEnumerable<string>? subjectGroups,
        IEnumerable<string>? administratorGroups) =>
        SignInPolicy.Normalize(subjectGroups).Overlaps(SignInPolicy.Normalize(administratorGroups));

    /// <summary>
    /// Checks whether a direct link may target an administrator account. A direct
    /// link carries no provider groups, so the administrator has to confirm it
    /// explicitly.
    /// </summary>
    /// <param name="confirmed">The explicit confirmation flag from the request.</param>
    /// <returns>True when the link may target an administrator.</returns>
    public static bool DirectLinkMayTargetAdministrator(bool confirmed) => confirmed;
}

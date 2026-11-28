using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// Why a sign-in was refused.
/// </summary>
public enum RefusalReason
{
    /// <summary>Not refused.</summary>
    None = 0,

    /// <summary>The provider did not supply a username.</summary>
    MissingUsername,

    /// <summary>The provider says the e-mail address is not verified.</summary>
    EmailNotVerified,

    /// <summary>No allowed groups are configured, so everybody is refused.</summary>
    NoAllowedGroupsConfigured,

    /// <summary>The user is not a member of any allowed group.</summary>
    NotInAllowedGroup,

    /// <summary>No Jellyfin user with that name exists.</summary>
    UserNotFound,

    /// <summary>The Jellyfin user is disabled.</summary>
    UserDisabled,

    /// <summary>The provider returned an error.</summary>
    ProviderError,

    /// <summary>The sign-in state was invalid or expired.</summary>
    InvalidState,

    /// <summary>Jellyfin could not create a session (for example device rules).</summary>
    SessionFailed
}

/// <summary>
/// User-facing text for refusals. Deliberately plain and free of detail that
/// would help someone probe the server.
/// </summary>
public static class RefusalMessages
{
    /// <summary>
    /// Gets the friendly message for a reason.
    /// </summary>
    /// <param name="reason">The refusal reason.</param>
    /// <returns>A sentence suitable for a web page.</returns>
    public static string Friendly(RefusalReason reason) => reason switch
    {
        RefusalReason.MissingUsername => "Your identity provider did not send a username, so sign-in cannot continue.",
        RefusalReason.EmailNotVerified => "Your e-mail address is not verified with your identity provider.",
        RefusalReason.NoAllowedGroupsConfigured => "Single sign-on is not open to anyone on this server yet. Ask the server owner for access.",
        RefusalReason.NotInAllowedGroup => "Your account is not allowed here. Ask the server owner for access.",
        RefusalReason.UserNotFound => "There is no Jellyfin account with that name. Ask the server owner to create one for you.",
        RefusalReason.UserDisabled => "That Jellyfin account is disabled. Ask the server owner for help.",
        RefusalReason.ProviderError => "Sign-in with your identity provider failed. Please try again.",
        RefusalReason.InvalidState => "Your sign-in session expired. Please start again.",
        RefusalReason.SessionFailed => "The server could not create a session for that account. Check the server log.",
        _ => "Sign-in was refused.",
    };
}

/// <summary>
/// The bits of an existing Jellyfin user the policy cares about.
/// </summary>
/// <param name="Username">The Jellyfin username.</param>
/// <param name="IsDisabled">Whether the account is disabled.</param>
/// <param name="IsAdministrator">Whether the account currently has the admin flag.</param>
public sealed record ExistingUser(string Username, bool IsDisabled, bool IsAdministrator);

/// <summary>
/// Everything the policy needs to make a decision.
/// </summary>
/// <param name="Username">Username claim value.</param>
/// <param name="Groups">Group claims.</param>
/// <param name="EmailVerified">The email_verified claim, if present.</param>
/// <param name="AllowedGroups">Configured allowed groups.</param>
/// <param name="AdminGroups">Configured admin groups.</param>
/// <param name="AllowCreateUsers">Whether unknown users may be created.</param>
/// <param name="ExistingUser">The matched Jellyfin user, if any.</param>
public sealed record PolicyRequest(
    string? Username,
    IReadOnlyCollection<string> Groups,
    bool? EmailVerified,
    IReadOnlyCollection<string> AllowedGroups,
    IReadOnlyCollection<string> AdminGroups,
    bool AllowCreateUsers,
    ExistingUser? ExistingUser);

/// <summary>
/// The outcome of the policy check.
/// </summary>
/// <param name="Allowed">True when the sign-in may proceed.</param>
/// <param name="CreateUser">True when a new Jellyfin user must be created.</param>
/// <param name="GrantAdmin">True when the admin flag must be granted.</param>
/// <param name="Reason">Why the sign-in was refused.</param>
public sealed record PolicyDecision(bool Allowed, bool CreateUser, bool GrantAdmin, RefusalReason Reason)
{
    /// <summary>Creates a refusal decision.</summary>
    /// <param name="reason">The refusal reason.</param>
    /// <returns>A decision that refuses the sign-in.</returns>
    public static PolicyDecision Refuse(RefusalReason reason) => new(false, false, false, reason);
}

/// <summary>
/// The sign-in safety rules, kept free of Jellyfin and network dependencies so
/// they can be unit tested directly.
/// </summary>
public static class SignInPolicy
{
    /// <summary>
    /// Evaluates the rules. Admin is only ever granted, never removed: a user
    /// who is not in an admin group keeps whatever flag they already have.
    /// </summary>
    /// <param name="request">The policy input.</param>
    /// <returns>The decision.</returns>
    public static PolicyDecision Evaluate(PolicyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Username))
        {
            return PolicyDecision.Refuse(RefusalReason.MissingUsername);
        }

        if (request.EmailVerified == false)
        {
            return PolicyDecision.Refuse(RefusalReason.EmailNotVerified);
        }

        var allowed = Normalize(request.AllowedGroups);
        if (allowed.Count == 0)
        {
            return PolicyDecision.Refuse(RefusalReason.NoAllowedGroupsConfigured);
        }

        var groups = Normalize(request.Groups);
        if (!groups.Overlaps(allowed))
        {
            return PolicyDecision.Refuse(RefusalReason.NotInAllowedGroup);
        }

        if (request.ExistingUser is { IsDisabled: true })
        {
            return PolicyDecision.Refuse(RefusalReason.UserDisabled);
        }

        if (request.ExistingUser is null && !request.AllowCreateUsers)
        {
            return PolicyDecision.Refuse(RefusalReason.UserNotFound);
        }

        var admin = Normalize(request.AdminGroups);
        return new PolicyDecision(
            Allowed: true,
            CreateUser: request.ExistingUser is null,
            GrantAdmin: groups.Overlaps(admin),
            Reason: RefusalReason.None);
    }

    /// <summary>
    /// Trims group names, drops empty entries and compares case-insensitively.
    /// </summary>
    /// <param name="values">The raw group names.</param>
    /// <returns>A normalized set.</returns>
    public static HashSet<string> Normalize(IEnumerable<string>? values)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (values is null)
        {
            return set;
        }

        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                set.Add(value.Trim());
            }
        }

        return set;
    }
}

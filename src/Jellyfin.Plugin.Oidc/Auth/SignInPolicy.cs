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

    /// <summary>The provider did not supply a stable subject identifier.</summary>
    MissingSubject,

    /// <summary>The provider says the e-mail address is not verified.</summary>
    EmailNotVerified,

    /// <summary>The provider did not say whether the e-mail address is verified.</summary>
    EmailVerificationMissing,

    /// <summary>No allowed groups are configured, so everybody is refused.</summary>
    NoAllowedGroupsConfigured,

    /// <summary>The user is not a member of any allowed group.</summary>
    NotInAllowedGroup,

    /// <summary>No Jellyfin user with that name exists.</summary>
    UserNotFound,

    /// <summary>The Jellyfin user is disabled.</summary>
    UserDisabled,

    /// <summary>The link points at a Jellyfin user that no longer exists.</summary>
    LinkedUserMissing,

    /// <summary>The matched Jellyfin user is already linked to a different identity.</summary>
    UsernameLinkedToAnotherAccount,

    /// <summary>A first-time link to an administrator needs an admin group.</summary>
    FirstLinkToAdministrator,

    /// <summary>The provider returned an error.</summary>
    ProviderError,

    /// <summary>The sign-in state was invalid or expired.</summary>
    InvalidState,

    /// <summary>Jellyfin could not create a session (for example device rules).</summary>
    SessionFailed,

    /// <summary>Too many pending sign-in requests were created from one network.</summary>
    TooManyRequests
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
        RefusalReason.MissingSubject => "Your identity provider did not send a stable account identifier, so sign-in cannot continue.",
        RefusalReason.EmailNotVerified => "Your e-mail address is not verified with your identity provider.",
        RefusalReason.EmailVerificationMissing => "Your identity provider did not confirm your e-mail address. Ask the server owner if your account should be allowed without that.",
        RefusalReason.NoAllowedGroupsConfigured => "Single sign-on is not open to anyone on this server yet. Ask the server owner for access.",
        RefusalReason.NotInAllowedGroup => "Your account is not allowed here. Ask the server owner for access.",
        RefusalReason.UserNotFound => "There is no Jellyfin account with that name. Ask the server owner to create one for you.",
        RefusalReason.UserDisabled => "That Jellyfin account is disabled. Ask the server owner for help.",
        RefusalReason.LinkedUserMissing => "The Jellyfin account linked to this sign-in no longer exists. Ask the server owner to link it again.",
        RefusalReason.UsernameLinkedToAnotherAccount => "This Jellyfin account is already linked to a different sign-in. Ask the server owner for help.",
        RefusalReason.FirstLinkToAdministrator => "That Jellyfin account cannot be linked to this sign-in. Ask the server owner for help.",
        RefusalReason.ProviderError => "Sign-in with your identity provider failed. Please try again.",
        RefusalReason.InvalidState => "Your sign-in session expired. Please start again.",
        RefusalReason.SessionFailed => "The server could not create a session for that account. Check the server log.",
        RefusalReason.TooManyRequests => "Too many sign-in requests are waiting from your network. Wait a minute and try again.",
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
/// What happens when an identity has no stored link yet.
/// </summary>
public enum FirstSignInMode
{
    /// <summary>
    /// Record a pending request and wait for an administrator to choose the
    /// Jellyfin account. Nothing is linked without that click. This is the
    /// default because the username claim is mutable at many providers.
    /// </summary>
    AdminApproval = 0,

    /// <summary>
    /// Match the username claim automatically (the pre-step-4 behaviour). Only
    /// safe when the provider does not let users change their own username.
    /// </summary>
    TrustUsername = 1,
}

/// <summary>
/// How the provider identity relates to the stored issuer+subject links.
/// </summary>
public enum IdentityLinkState
{
    /// <summary>No link yet: this is the first sign-in for this subject, matched by username.</summary>
    FirstSignIn = 0,

    /// <summary>The subject is linked to an existing Jellyfin user.</summary>
    Linked,

    /// <summary>The subject is linked to a Jellyfin user that has been deleted.</summary>
    LinkedUserMissing,

    /// <summary>The username matched a Jellyfin user that is already linked to another subject.</summary>
    UsernameLinkedElsewhere,
}

/// <summary>
/// Everything the policy needs to make a decision.
/// </summary>
public sealed record PolicyRequest
{
    /// <summary>Gets the username claim value.</summary>
    public string? Username { get; init; }

    /// <summary>Gets the provider's stable subject identifier.</summary>
    public string? Subject { get; init; }

    /// <summary>Gets the group claims.</summary>
    public IReadOnlyCollection<string> Groups { get; init; } = Array.Empty<string>();

    /// <summary>Gets the email_verified claim, if the provider sent one.</summary>
    public bool? EmailVerified { get; init; }

    /// <summary>Gets a value indicating whether a missing email_verified claim is a refusal.</summary>
    public bool RequireVerifiedEmail { get; init; } = true;

    /// <summary>Gets the configured allowed groups.</summary>
    public IReadOnlyCollection<string> AllowedGroups { get; init; } = Array.Empty<string>();

    /// <summary>Gets the configured admin groups.</summary>
    public IReadOnlyCollection<string> AdminGroups { get; init; } = Array.Empty<string>();

    /// <summary>Gets a value indicating whether unknown users may be created.</summary>
    public bool AllowCreateUsers { get; init; }

    /// <summary>Gets what happens when the identity has no stored link yet.</summary>
    public FirstSignInMode FirstSignInMode { get; init; } = FirstSignInMode.AdminApproval;

    /// <summary>Gets how the identity relates to the stored links.</summary>
    public IdentityLinkState Link { get; init; } = IdentityLinkState.FirstSignIn;

    /// <summary>Gets the Jellyfin user the policy acts on, if any.</summary>
    public ExistingUser? ExistingUser { get; init; }
}

/// <summary>
/// The outcome of the policy check.
/// </summary>
/// <param name="Allowed">True when the sign-in may proceed.</param>
/// <param name="CreateUser">True when a new Jellyfin user must be created.</param>
/// <param name="GrantAdmin">True when the admin flag must be granted.</param>
/// <param name="LinkIdentity">
/// True when the issuer+subject link must be stored for this sign-in.
/// </param>
/// <param name="Reason">Why the sign-in was refused.</param>
/// <param name="PendingApproval">
/// True when the sign-in was not refused but is waiting for an administrator
/// to choose the Jellyfin account. No session is created and no link is made.
/// </param>
public sealed record PolicyDecision(
    bool Allowed,
    bool CreateUser,
    bool GrantAdmin,
    bool LinkIdentity,
    RefusalReason Reason,
    bool PendingApproval = false)
{
    /// <summary>Creates a refusal decision.</summary>
    /// <param name="reason">The refusal reason.</param>
    /// <returns>A decision that refuses the sign-in.</returns>
    public static PolicyDecision Refuse(RefusalReason reason) => new(false, false, false, false, reason);

    /// <summary>Creates a decision that waits for an administrator.</summary>
    /// <returns>A decision that records a pending request instead of signing in.</returns>
    public static PolicyDecision Pending() => new(false, false, false, false, RefusalReason.None, PendingApproval: true);
}

/// <summary>
/// The sign-in safety rules, kept free of Jellyfin and network dependencies so
/// they can be unit tested directly.
/// </summary>
public static class SignInPolicy
{
    /// <summary>
    /// Evaluates the rules.
    /// <para>
    /// Identity is taken from the link, never from the username claim: once a
    /// subject is bound to a Jellyfin user, a renamed provider account keeps
    /// its original Jellyfin account and can never become somebody else.
    /// </para>
    /// <para>
    /// Admin is only ever granted, never removed: a user who is not in an admin
    /// group keeps whatever flag they already have.
    /// </para>
    /// </summary>
    /// <param name="request">The policy input.</param>
    /// <returns>The decision.</returns>
    public static PolicyDecision Evaluate(PolicyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Subject))
        {
            return PolicyDecision.Refuse(RefusalReason.MissingSubject);
        }

        var linked = request.Link == IdentityLinkState.Linked;

        // The username only matters when it is used to find the account for the
        // very first time. Once linked, the username claim is ignored entirely.
        if (!linked && string.IsNullOrWhiteSpace(request.Username))
        {
            return PolicyDecision.Refuse(RefusalReason.MissingUsername);
        }

        if (request.EmailVerified == false)
        {
            return PolicyDecision.Refuse(RefusalReason.EmailNotVerified);
        }

        if (request.EmailVerified is null && request.RequireVerifiedEmail)
        {
            return PolicyDecision.Refuse(RefusalReason.EmailVerificationMissing);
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

        if (request.Link == IdentityLinkState.LinkedUserMissing)
        {
            return PolicyDecision.Refuse(RefusalReason.LinkedUserMissing);
        }

        if (request.Link == IdentityLinkState.UsernameLinkedElsewhere)
        {
            return PolicyDecision.Refuse(RefusalReason.UsernameLinkedToAnotherAccount);
        }

        if (request.ExistingUser is { IsDisabled: true })
        {
            return PolicyDecision.Refuse(RefusalReason.UserDisabled);
        }

        var create = request.ExistingUser is null;
        if (create && !request.AllowCreateUsers)
        {
            return PolicyDecision.Refuse(RefusalReason.UserNotFound);
        }

        // With approval mode nothing is signed in or linked on the first
        // sign-in, not even for a username match: an administrator records the
        // request and chooses the Jellyfin account. The checks above (groups,
        // e-mail, disabled accounts, unknown users, links to other identities)
        // still refuse before a request is recorded.
        if (!linked && request.FirstSignInMode == FirstSignInMode.AdminApproval)
        {
            return PolicyDecision.Pending();
        }

        var admin = Normalize(request.AdminGroups);
        var inAdminGroup = groups.Overlaps(admin);

        // A brand-new identity must not be able to claim an existing
        // administrator account just by renaming itself to that username.
        if (create == false
            && request.Link == IdentityLinkState.FirstSignIn
            && request.ExistingUser!.IsAdministrator
            && !inAdminGroup)
        {
            return PolicyDecision.Refuse(RefusalReason.FirstLinkToAdministrator);
        }

        return new PolicyDecision(
            Allowed: true,
            CreateUser: create,
            GrantAdmin: create == false && inAdminGroup,
            LinkIdentity: request.Link == IdentityLinkState.FirstSignIn,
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

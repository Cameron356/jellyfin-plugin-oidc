using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Authentication;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// The result of applying the policy and creating a Jellyfin session.
/// </summary>
/// <param name="Success">Whether sign-in succeeded.</param>
/// <param name="Reason">Refusal reason when it did not.</param>
/// <param name="AuthenticationResult">The Jellyfin session when it did.</param>
/// <param name="CreatedUser">Whether a Jellyfin user was created.</param>
/// <param name="GrantedAdmin">Whether the admin flag was granted.</param>
/// <param name="Pending">Whether the sign-in is waiting for administrator approval.</param>
/// <param name="PendingId">The pending request id, when <paramref name="Pending"/> is true.</param>
public sealed record SignInOutcome(
    bool Success,
    RefusalReason Reason,
    AuthenticationResult? AuthenticationResult,
    bool CreatedUser,
    bool GrantedAdmin,
    bool Pending = false,
    Guid? PendingId = null);

/// <summary>
/// Applies the sign-in policy to a validated set of claims and, when allowed,
/// creates a normal Jellyfin session for the matched user.
/// <para>
/// Accounts are bound to the provider's issuer + subject. By default an
/// identity with no link is not signed in at all: it becomes a pending request
/// and an administrator chooses the Jellyfin account. In the opt-in
/// "trust username" mode the username claim finds the account on the first
/// sign-in only; after a link exists it is ignored, so renaming the provider
/// account cannot move a sign-in to another Jellyfin account.
/// </para>
/// </summary>
public sealed class SignInService
{
    private readonly IUserManager _users;
    private readonly ISessionManager _sessions;
    private readonly AccountLinkStore _links;
    private readonly PendingRequestStore _pending;
    private readonly SignInRateLimits _rateLimits;
    private readonly AuditLog _audit;
    private readonly ILogger<SignInService> _log;

    /// <summary>
    /// Initializes a new instance of the <see cref="SignInService"/> class.
    /// </summary>
    /// <param name="users">Jellyfin user manager.</param>
    /// <param name="sessions">Jellyfin session manager.</param>
    /// <param name="links">Issuer+subject link store.</param>
    /// <param name="pending">Pending approval requests.</param>
    /// <param name="rateLimits">Per-IP sign-in limits.</param>
    /// <param name="audit">Audit log.</param>
    /// <param name="log">Logger.</param>
    public SignInService(
        IUserManager users,
        ISessionManager sessions,
        AccountLinkStore links,
        PendingRequestStore pending,
        SignInRateLimits rateLimits,
        AuditLog audit,
        ILogger<SignInService> log)
    {
        _users = users;
        _sessions = sessions;
        _links = links;
        _pending = pending;
        _rateLimits = rateLimits;
        _audit = audit;
        _log = log;
    }

    /// <summary>
    /// Evaluates the policy, updates the admin flag if (and only if) an admin
    /// group matched, stores the identity link and creates a Jellyfin session.
    /// </summary>
    /// <param name="issuer">Normalized issuer the identity belongs to.</param>
    /// <param name="subject">The provider's stable subject identifier.</param>
    /// <param name="username">Username from the identity provider.</param>
    /// <param name="email">E-mail claim from the identity provider (pending display only).</param>
    /// <param name="groups">Groups from the identity provider.</param>
    /// <param name="emailVerified">The email_verified claim, if present.</param>
    /// <param name="deviceId">Browser/device id.</param>
    /// <param name="deviceName">Device name.</param>
    /// <param name="app">Client name.</param>
    /// <param name="appVersion">Client version.</param>
    /// <param name="remoteIp">Remote IP for the session.</param>
    /// <param name="configuration">Plugin configuration.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome.</returns>
    public async Task<SignInOutcome> SignInAsync(
        string? issuer,
        string? subject,
        string? username,
        string? email,
        IReadOnlyCollection<string> groups,
        bool? emailVerified,
        string deviceId,
        string deviceName,
        string app,
        string appVersion,
        string? remoteIp,
        PluginConfiguration configuration,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var cleanIssuer = OidcOptionsFactory.NormalizeIssuer(issuer);
        var cleanSubject = SafeText.Clean(subject, 512);
        var trimmedName = SafeText.Clean(username, 128);

        var (linkState, matched) = ResolveIdentity(cleanIssuer, cleanSubject, trimmedName);
        var existing = matched is null
            ? null
            : new ExistingUser(
                matched.Username,
                matched.HasPermission(PermissionKind.IsDisabled),
                matched.HasPermission(PermissionKind.IsAdministrator));

        var decision = SignInPolicy.Evaluate(new PolicyRequest
        {
            Username = trimmedName,
            Subject = cleanSubject,
            Groups = groups,
            EmailVerified = emailVerified,
            RequireVerifiedEmail = configuration.RequireVerifiedEmail,
            AllowedGroups = configuration.AllowedGroups,
            AdminGroups = configuration.AdminGroups,
            AllowCreateUsers = configuration.AllowCreatingNewUsers,
            FirstSignInMode = configuration.FirstSignInMode,
            Link = linkState,
            ExistingUser = existing,
        });

        if (!decision.Allowed && !decision.PendingApproval)
        {
            // Name the account we know about (the linked one when there is one,
            // otherwise the claimed username) so refusals are useful in the
            // admin view.
            var auditName = SafeText.Clean(matched?.Username) ?? trimmedName;
            _audit.Add("refused", auditName, decision.Reason.ToString());
            _log.LogInformation(
                "OIDC sign-in refused for {User}: {Reason}",
                auditName ?? "(no username)",
                decision.Reason);
            return new SignInOutcome(false, decision.Reason, null, false, false);
        }

        if (decision.PendingApproval)
        {
            // Everything that can refuse the person has already run. Only the
            // "which Jellyfin account?" decision is left, and only an
            // administrator may make it.
            if (!_rateLimits.PendingPerIp.TryAcquire(remoteIp ?? "unknown"))
            {
                _audit.Add("refused", trimmedName, RefusalReason.TooManyRequests.ToString());
                _log.LogWarning("OIDC pending request refused for {User}: too many requests from {Ip}", trimmedName, remoteIp);
                return new SignInOutcome(false, RefusalReason.TooManyRequests, null, false, false);
            }

            var pending = _pending.AddOrUpdate(
                cleanIssuer,
                cleanSubject!,
                trimmedName,
                email,
                emailVerified,
                groups,
                matched?.Id,
                matched?.Username);

            _audit.Add("approval-requested", pending.Username, null);
            _log.LogInformation(
                "OIDC sign-in for {User} is waiting for administrator approval",
                pending.Username);
            return new SignInOutcome(false, RefusalReason.None, null, false, false, Pending: true, PendingId: pending.Id);
        }

        var user = matched;
        var created = false;
        if (decision.CreateUser)
        {
            user = await _users.CreateUserAsync(trimmedName!).ConfigureAwait(false);
            created = true;
            _audit.Add("user-created", SafeText.Clean(user.Username), null);
            _log.LogInformation("OIDC sign-in created Jellyfin user {User}", SafeText.Clean(user.Username));
        }

        if (user is null)
        {
            return new SignInOutcome(false, RefusalReason.UserNotFound, null, created, false);
        }

        if (decision.LinkIdentity)
        {
            if (string.IsNullOrEmpty(cleanIssuer) || string.IsNullOrEmpty(cleanSubject))
            {
                _audit.Add("refused", user.Username, RefusalReason.MissingSubject.ToString());
                return new SignInOutcome(false, RefusalReason.MissingSubject, null, created, false);
            }

            var linkResult = _links.Link(cleanIssuer, cleanSubject, user.Id, user.Username);
            if (linkResult is AccountLinkResult.UserLinkedToOtherSubject or AccountLinkResult.SubjectLinkedToOtherUser)
            {
                _audit.Add("refused", user.Username, "identity-already-linked");
                _log.LogWarning(
                    "OIDC sign-in refused for {User}: the identity is already linked to another account ({Result})",
                    user.Username,
                    linkResult);
                return new SignInOutcome(false, RefusalReason.UsernameLinkedToAnotherAccount, null, created, false);
            }

            _audit.Add("account-linked", user.Username, null);
            _log.LogInformation("OIDC sign-in linked {User} to a provider identity", user.Username);
        }
        else if (linkState == IdentityLinkState.Linked
                 && !string.IsNullOrEmpty(trimmedName)
                 && !string.Equals(trimmedName, user.Username, StringComparison.OrdinalIgnoreCase))
        {
            // Worth seeing in the audit view: the provider account changed its
            // name, and the stored link kept the sign-in on the same account.
            _audit.Add("username-ignored", user.Username, trimmedName);
            _log.LogInformation(
                "OIDC sign-in for {User} ignored the provider username claim {Claim}",
                user.Username,
                trimmedName);
        }

        var grantedAdmin = false;
        if (decision.GrantAdmin && !user.HasPermission(PermissionKind.IsAdministrator))
        {
            user.SetPermission(PermissionKind.IsAdministrator, true);
            await _users.UpdateUserAsync(user).ConfigureAwait(false);
            grantedAdmin = true;
            _audit.Add("admin-granted", user.Username, null);
            _log.LogInformation("OIDC sign-in granted administrator to {User}", user.Username);
        }

        try
        {
            var result = await _sessions.AuthenticateDirect(new AuthenticationRequest
            {
                UserId = user.Id,
                Username = user.Username,
                App = string.IsNullOrWhiteSpace(app) ? "Jellyfin Web" : app.Trim(),
                AppVersion = string.IsNullOrWhiteSpace(appVersion) ? "unknown" : appVersion.Trim(),
                DeviceId = deviceId,
                DeviceName = string.IsNullOrWhiteSpace(deviceName) ? "Web Browser" : deviceName.Trim(),
                RemoteEndPoint = remoteIp,
            }).ConfigureAwait(false);

            _audit.Add("sign-in", user.Username, null);
            _log.LogInformation("OIDC sign-in: {User}", user.Username);
            return new SignInOutcome(true, RefusalReason.None, result, created, grantedAdmin);
        }
        catch (Exception ex) when (ex is AuthenticationException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Never log the exception message verbatim: it can include usernames.
            _audit.Add("refused", user.Username, RefusalReason.SessionFailed.ToString());
            _log.LogWarning("OIDC sign-in could not create a session for {User}: {Type}", user.Username, ex.GetType().Name);
            return new SignInOutcome(false, RefusalReason.SessionFailed, null, created, grantedAdmin);
        }
    }

    /// <summary>
    /// Works out which Jellyfin account this sign-in belongs to: the stored
    /// link when there is one, otherwise a case-insensitive username match.
    /// </summary>
    private (IdentityLinkState State, User? User) ResolveIdentity(
        string issuer,
        string? subject,
        string? username)
    {
        if (string.IsNullOrEmpty(issuer) || subject is null)
        {
            return (IdentityLinkState.FirstSignIn, null);
        }

        if (_links.TryGet(issuer, subject, out var link))
        {
            var linked = _users.GetUserById(link.UserId);
            if (linked is null)
            {
                return (IdentityLinkState.LinkedUserMissing, null);
            }

            return (IdentityLinkState.Linked, linked);
        }

        if (username is null)
        {
            return (IdentityLinkState.FirstSignIn, null);
        }

        var byName = _users.GetUserByName(username);
        if (byName is null)
        {
            return (IdentityLinkState.FirstSignIn, null);
        }

        if (_links.FindForUser(issuer, byName.Id) is not null)
        {
            return (IdentityLinkState.UsernameLinkedElsewhere, byName);
        }

        return (IdentityLinkState.FirstSignIn, byName);
    }
}

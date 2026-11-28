using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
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
public sealed record SignInOutcome(
    bool Success,
    RefusalReason Reason,
    AuthenticationResult? AuthenticationResult,
    bool CreatedUser,
    bool GrantedAdmin);

/// <summary>
/// Applies the sign-in policy to a validated set of claims and, when allowed,
/// creates a normal Jellyfin session for the matched user.
/// </summary>
public sealed class SignInService
{
    private readonly IUserManager _users;
    private readonly ISessionManager _sessions;
    private readonly AuditLog _audit;
    private readonly ILogger<SignInService> _log;

    /// <summary>
    /// Initializes a new instance of the <see cref="SignInService"/> class.
    /// </summary>
    /// <param name="users">Jellyfin user manager.</param>
    /// <param name="sessions">Jellyfin session manager.</param>
    /// <param name="audit">Audit log.</param>
    /// <param name="log">Logger.</param>
    public SignInService(IUserManager users, ISessionManager sessions, AuditLog audit, ILogger<SignInService> log)
    {
        _users = users;
        _sessions = sessions;
        _audit = audit;
        _log = log;
    }

    /// <summary>
    /// Evaluates the policy, updates the admin flag if (and only if) an admin
    /// group matched, and creates a Jellyfin session.
    /// </summary>
    /// <param name="username">Username from the identity provider.</param>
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
        string? username,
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

        var trimmedName = username?.Trim();
        var existing = string.IsNullOrWhiteSpace(trimmedName) ? null : _users.GetUserByName(trimmedName);

        ExistingUser? snapshot = null;
        if (existing is not null)
        {
            snapshot = new ExistingUser(
                existing.Username,
                existing.HasPermission(PermissionKind.IsDisabled),
                existing.HasPermission(PermissionKind.IsAdministrator));
        }

        var decision = SignInPolicy.Evaluate(new PolicyRequest(
            trimmedName,
            groups,
            emailVerified,
            configuration.AllowedGroups,
            configuration.AdminGroups,
            configuration.AllowCreatingNewUsers,
            snapshot));

        if (!decision.Allowed)
        {
            _audit.Add("refused", trimmedName, decision.Reason.ToString());
            _log.LogInformation("OIDC sign-in refused for {User}: {Reason}", trimmedName ?? "(no username)", decision.Reason);
            return new SignInOutcome(false, decision.Reason, null, false, false);
        }

        var user = existing;
        var created = false;
        if (decision.CreateUser)
        {
            user = await _users.CreateUserAsync(trimmedName!).ConfigureAwait(false);
            created = true;
            _audit.Add("user-created", user.Username, null);
            _log.LogInformation("OIDC sign-in created Jellyfin user {User}", user.Username);
        }

        var grantedAdmin = false;
        if (user is null)
        {
            return new SignInOutcome(false, RefusalReason.UserNotFound, null, created, false);
        }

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
}

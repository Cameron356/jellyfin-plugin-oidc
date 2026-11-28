using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Oidc.Auth;
using Jellyfin.Plugin.Oidc.Web;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Oidc.Api;

/// <summary>
/// Admin endpoints for the configuration page.
/// </summary>
[ApiController]
[Authorize(Policy = Policies.RequiresElevation)]
[Route("sso/admin")]
public class AdminController : ControllerBase
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IUserManager _users;
    private readonly AccountLinkStore _links;
    private readonly PendingRequestStore _pending;
    private readonly AuditLog _audit;
    private readonly ILogger<AdminController> _log;

    /// <summary>
    /// Initializes a new instance of the <see cref="AdminController"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="users">Jellyfin user manager (for link display).</param>
    /// <param name="links">Issuer+subject link store.</param>
    /// <param name="pending">Pending approval requests.</param>
    /// <param name="audit">Audit log.</param>
    /// <param name="log">Logger.</param>
    public AdminController(
        IHttpClientFactory httpClientFactory,
        IUserManager users,
        AccountLinkStore links,
        PendingRequestStore pending,
        AuditLog audit,
        ILogger<AdminController> log)
    {
        _httpClientFactory = httpClientFactory;
        _users = users;
        _links = links;
        _pending = pending;
        _audit = audit;
        _log = log;
    }

    /// <summary>
    /// Gets the current configuration (never including the client secret).
    /// </summary>
    /// <returns>The configuration.</returns>
    [HttpGet("config")]
    public ActionResult GetConfiguration()
    {
        var plugin = OidcPlugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Plugin is not loaded." });
        }

        var config = plugin.Configuration;
        return new JsonResult(new
        {
            issuer = config.Issuer,
            clientId = config.ClientId,
            hasClientSecret = !string.IsNullOrWhiteSpace(config.ClientSecret),
            scopes = config.Scopes,
            usernameClaim = config.UsernameClaim,
            groupsClaim = config.GroupsClaim,
            allowedGroups = config.AllowedGroups,
            adminGroups = config.AdminGroups,
            buttonText = config.ButtonText,
            showLoginButton = config.ShowLoginButton,
            fileTransformationDetected = LoginButton.IsFileTransformationAvailable(),
            loginButtonRegistered = LoginButton.IsRegistered,
            firstSignInMode = config.FirstSignInMode == FirstSignInMode.TrustUsername
                ? "trust-username"
                : "admin-approval",
            allowCreatingNewUsers = config.AllowCreatingNewUsers,
            requireVerifiedEmail = config.RequireVerifiedEmail,
            allowInsecureCookies = config.AllowInsecureCookies,
            publicBaseUrl = config.PublicBaseUrl,
        });
    }

    /// <summary>
    /// Saves the configuration.
    /// </summary>
    /// <param name="request">The new settings.</param>
    /// <returns>Warnings, if any.</returns>
    [HttpPost("config")]
    public ActionResult SaveConfiguration([FromBody] SaveRequest request)
    {
        var plugin = OidcPlugin.Instance;
        if (plugin is null)
        {
            return StatusCode(503, new { message = "Plugin is not loaded." });
        }

        if (request is null)
        {
            return BadRequest(new { message = "No settings were supplied." });
        }

        var issuer = OidcOptionsFactory.NormalizeIssuer(request.Issuer);
        try
        {
            OidcOptionsFactory.ValidateIssuer(issuer);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }

        var clientId = (request.ClientId ?? string.Empty).Trim();
        if (clientId.Length == 0)
        {
            return BadRequest(new { message = "A client id is required." });
        }

        var publicBaseUrl = (request.PublicBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (publicBaseUrl.Length > 0
            && (!Uri.TryCreate(publicBaseUrl, UriKind.Absolute, out var baseUri)
                || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps)))
        {
            return BadRequest(new { message = "The public base URL must be an absolute http(s) URL." });
        }

        var usernameClaim = (request.UsernameClaim ?? string.Empty).Trim();
        if (usernameClaim.Length == 0)
        {
            return BadRequest(new { message = "A username claim is required." });
        }

        var groupsClaim = (request.GroupsClaim ?? string.Empty).Trim();
        if (groupsClaim.Length == 0)
        {
            return BadRequest(new { message = "A groups claim is required." });
        }

        var current = plugin.Configuration;
        var firstSignInMode = current.FirstSignInMode;
        if (!string.IsNullOrWhiteSpace(request.FirstSignInMode))
        {
            switch (request.FirstSignInMode.Trim().ToLowerInvariant())
            {
                case "admin-approval":
                    firstSignInMode = FirstSignInMode.AdminApproval;
                    break;
                case "trust-username":
                    firstSignInMode = FirstSignInMode.TrustUsername;
                    break;
                default:
                    return BadRequest(new { message = "Unknown first sign-in mode." });
            }
        }

        // The unsafe mode is a one-click account takeover at providers where
        // users can rename themselves, so it is only saved with an explicit
        // acknowledgement (the page makes the administrator type "I understand").
        if (firstSignInMode == FirstSignInMode.TrustUsername && !request.ConfirmUnsafeFirstSignIn)
        {
            return BadRequest(new
            {
                saved = false,
                reason = "unsafe-mode-not-confirmed",
                message = "Trusting the username claim is unsafe: every unlinked account is claimable by name. "
                    + "On this page, type \"I understand\" to confirm the mode before saving.",
            });
        }

        var config = new PluginConfiguration
        {
            Issuer = issuer,
            ClientId = clientId,
            ClientSecret = request.ClearClientSecret
                ? string.Empty
                : string.IsNullOrWhiteSpace(request.ClientSecret)
                    ? current.ClientSecret
                    : request.ClientSecret.Trim(),
            UsernameClaim = usernameClaim,
            GroupsClaim = groupsClaim,
            AllowedGroups = CleanGroups(request.AllowedGroups),
            AdminGroups = CleanGroups(request.AdminGroups),
            ButtonText = string.IsNullOrWhiteSpace(request.ButtonText)
                ? "Sign in with single sign-on"
                : request.ButtonText.Trim(),
            ShowLoginButton = request.ShowLoginButton ?? current.ShowLoginButton,
            FirstSignInMode = firstSignInMode,
            AllowCreatingNewUsers = request.AllowCreatingNewUsers,
            RequireVerifiedEmail = request.RequireVerifiedEmail ?? current.RequireVerifiedEmail,
            AllowInsecureCookies = request.AllowInsecureCookies ?? false,
            PublicBaseUrl = publicBaseUrl,
        };

        config.Scopes = (request.Scopes ?? string.Empty).Trim();
        if (config.Scopes.Length == 0)
        {
            config.Scopes = "openid profile email";
        }

        // Build a complete new configuration object and swap it in one step.
        // In-flight sign-ins read the old instance and never see a half-written
        // configuration (for example new groups with the old issuer).
        plugin.UpdateConfiguration(config);
        _log.LogInformation("OIDC settings updated by an administrator");

        var warnings = new List<string>();
        if (config.ShowLoginButton)
        {
            if (!LoginButton.TryRegister(_log))
            {
                warnings.Add(
                    "The login-page button is on, but the File Transformation plugin was not found. Install it and "
                    + "restart Jellyfin, or add <script src=\"/sso/login.js\" defer></script> to web/index.html. Until "
                    + "then the button does not appear.");
            }
        }
        else
        {
            LoginButton.TryUnregister(_log);
        }

        if (config.AllowedGroups.Length == 0)
        {
            warnings.Add("No allowed groups are configured: every sign-in will be refused.");
        }

        if (config.AllowInsecureCookies)
        {
            warnings.Add("Insecure cookies are enabled: only use this on a plain-HTTP test server.");
        }

        if (config.FirstSignInMode == FirstSignInMode.TrustUsername)
        {
            warnings.Add(
                "Trusting the username claim can let someone take over another account: every Jellyfin account "
                + "that has not been linked yet is claimable by anyone who can rename their provider account to that "
                + "name. Use admin approval unless your provider does not let users change their own username.");
        }

        if (string.IsNullOrWhiteSpace(config.PublicBaseUrl))
        {
            warnings.Add("Sign-in cannot start until the public base URL is set.");
        }

        return new JsonResult(new { saved = true, warnings });
    }

    /// <summary>
    /// Fetches the provider's discovery document and reports the endpoints.
    /// </summary>
    /// <param name="request">The issuer to test.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The discovery summary or an error.</returns>
    [HttpPost("test")]
    public async Task<ActionResult> TestConnection([FromBody] TestRequest request, CancellationToken cancellationToken)
    {
        var issuer = OidcOptionsFactory.NormalizeIssuer(request?.Issuer);
        try
        {
            OidcOptionsFactory.ValidateIssuer(issuer);
        }
        catch (InvalidOperationException ex)
        {
            return new JsonResult(new { ok = false, error = ex.Message });
        }

        var url = issuer + "/.well-known/openid-configuration";
        try
        {
            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(10);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Jellyfin-Plugin-OIDC/1.0");

            var body = await client.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            string? Read(string name) =>
                root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

            var discoveredIssuer = Read("issuer");
            string? warning = null;
            if (!string.Equals(
                    OidcOptionsFactory.NormalizeIssuer(discoveredIssuer),
                    issuer,
                    StringComparison.OrdinalIgnoreCase))
            {
                warning = $"The discovery document says the issuer is '{discoveredIssuer}', which does not match '{issuer}'.";
            }

            var scopesSupported = root.TryGetProperty("scopes_supported", out var scopes) && scopes.ValueKind == JsonValueKind.Array
                ? scopes.EnumerateArray().Select(s => s.GetString()).OfType<string>().ToArray()
                : Array.Empty<string>();
            var claimsSupported = root.TryGetProperty("claims_supported", out var claims) && claims.ValueKind == JsonValueKind.Array
                ? claims.EnumerateArray().Select(s => s.GetString()).OfType<string>().ToArray()
                : Array.Empty<string>();
            var advertisesEmailVerified = claimsSupported.Contains("email_verified", StringComparer.OrdinalIgnoreCase);

            return new JsonResult(new
            {
                ok = true,
                issuer = discoveredIssuer,
                authorizationEndpoint = Read("authorization_endpoint"),
                tokenEndpoint = Read("token_endpoint"),
                jwksUri = Read("jwks_uri"),
                userinfoEndpoint = Read("userinfo_endpoint"),
                scopesSupported,
                claimsSupported,
                advertisesEmailVerified,
                emailVerifiedHint = advertisesEmailVerified
                    ? null
                    : "This provider does not advertise email_verified. If its tokens never include that claim, "
                        + "every sign-in will be refused while \"Require a verified e-mail address\" is on. Turn that "
                        + "setting off unless the provider really sends email_verified.",
                warning,
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            _log.LogWarning("OIDC discovery test failed: {Type}", ex.GetType().Name);
            return new JsonResult(new
            {
                ok = false,
                error = "Could not load the discovery document (" + ex.GetType().Name + "). Check the issuer URL and that the server can reach it.",
            });
        }
    }

    /// <summary>
    /// Lists the stored provider-identity links. These are what bind a provider
    /// account to a Jellyfin account; the username claim is not used after the
    /// first sign-in.
    /// </summary>
    /// <returns>The links, newest activity last.</returns>
    [HttpGet("links")]
    public ActionResult GetLinks()
    {
        var rows = _links.All().Select(link =>
        {
            var user = _users.GetUserById(link.UserId);
            return new
            {
                issuer = link.Issuer,
                subject = link.Subject,
                userId = link.UserId,
                username = user?.Username ?? link.Username,
                userExists = user is not null,
                linkedAt = link.LinkedAt,
            };
        }).ToArray();

        return new JsonResult(new { links = rows, loadError = _links.LastError });
    }

    /// <summary>
    /// Removes one provider-identity link. The user is not changed in any other
    /// way; their next sign-in goes through the first-time username match again.
    /// </summary>
    /// <param name="request">The link to remove.</param>
    /// <returns>Whether a link was removed.</returns>
    [HttpPost("unlink")]
    public ActionResult Unlink([FromBody] UnlinkRequest request)
    {
        if (request is null
            || string.IsNullOrWhiteSpace(request.Issuer)
            || string.IsNullOrWhiteSpace(request.Subject))
        {
            return BadRequest(new { message = "An issuer and a subject are required." });
        }

        // Links are stored under the normalized issuer (trimmed, no trailing
        // slash). Normalize here too, or a trailing slash silently no-ops while
        // the binding stays in force.
        var issuer = OidcOptionsFactory.NormalizeIssuer(request.Issuer);
        if (issuer.Length == 0)
        {
            return BadRequest(new { message = "An issuer is required." });
        }

        var removed = _links.Unlink(issuer, request.Subject.Trim());
        if (removed is null)
        {
            return new JsonResult(new
            {
                removed = false,
                reason = "not-found",
                message = "No link exists for that issuer and subject.",
            })
            {
                StatusCode = StatusCodes.Status404NotFound,
            };
        }

        _audit.Add("account-unlinked", SafeText.Clean(removed.Username), null);
        _log.LogInformation(
            "OIDC account link removed by an administrator: {User} on {Issuer}",
            SafeText.Clean(removed.Username),
            removed.Issuer);
        return new JsonResult(new { removed = true });
    }

    /// <summary>
    /// Lists the Jellyfin users an administrator can link an identity to.
    /// </summary>
    /// <returns>Id, name and flags for every user.</returns>
    [HttpGet("users")]
    public ActionResult GetUsers()
    {
        var users = _users.GetUsers()
            .OrderBy(user => user.Username, StringComparer.OrdinalIgnoreCase)
            .Select(user => new
            {
                id = user.Id,
                username = user.Username,
                isAdministrator = user.HasPermission(PermissionKind.IsAdministrator),
                isDisabled = user.HasPermission(PermissionKind.IsDisabled),
            })
            .ToArray();

        return new JsonResult(new { users });
    }

    /// <summary>
    /// Lists the first sign-ins that are waiting for an administrator to choose
    /// the Jellyfin account. Nothing in this list has been linked or signed in.
    /// </summary>
    /// <returns>The pending requests, newest first.</returns>
    [HttpGet("pending")]
    public ActionResult GetPending()
    {
        var rows = _pending.All().Select(entry =>
        {
            User? suggested = entry.SuggestedUserId is Guid id ? _users.GetUserById(id) : null;
            AccountLink? suggestedLink = entry.SuggestedUserId is Guid linkedId
                ? _links.FindForUser(entry.Issuer, linkedId)
                : null;
            var suggestedLinked = suggestedLink is not null;
            // The subject is the only identifier a rename attack cannot forge.
            // The page compares it with the link the suggested account already
            // has, so the administrator sees when approval would bind this
            // request to an account that belongs to somebody else.
            var suggestedLinkedToOtherSubject = suggestedLink is not null
                && !string.Equals(suggestedLink.Subject, entry.Subject, StringComparison.Ordinal);
            return new
            {
                id = entry.Id,
                issuer = entry.Issuer,
                subject = entry.Subject,
                username = entry.Username,
                email = entry.Email,
                emailVerified = entry.EmailVerified,
                groups = entry.Groups,
                createdAt = entry.CreatedAt,
                suggestedUserId = entry.SuggestedUserId,
                suggestedUsername = suggested?.Username ?? entry.SuggestedUsername,
                suggestedUserExists = suggested is not null,
                suggestedUserIsAdministrator = suggested?.HasPermission(PermissionKind.IsAdministrator) ?? false,
                suggestedUserIsDisabled = suggested?.HasPermission(PermissionKind.IsDisabled) ?? false,
                suggestedUserIsLinked = suggestedLinked,
                suggestedUserLinkedSubject = suggestedLink?.Subject,
                suggestedUserIsLinkedToOtherSubject = suggestedLinkedToOtherSubject,
            };
        }).ToArray();

        return new JsonResult(new { pending = rows, capacity = _pending.Capacity });
    }

    /// <summary>
    /// Approves a pending first sign-in: links the provider identity to a
    /// Jellyfin user (or creates one, when that is enabled).
    /// </summary>
    /// <param name="request">The request id and the chosen account.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether the link was made.</returns>
    [HttpPost("pending/approve")]
    public async Task<ActionResult> ApprovePending([FromBody] ApproveRequest request, CancellationToken cancellationToken)
    {
        if (request is null || request.Id is null || request.Id == Guid.Empty)
        {
            return BadRequest(new { approved = false, reason = "bad-request", message = "A request id is required." });
        }

        var entry = _pending.Find(request.Id.Value);
        if (entry is null)
        {
            return new JsonResult(new
            {
                approved = false,
                reason = "not-found",
                message = "That request is no longer waiting.",
            })
            {
                StatusCode = StatusCodes.Status404NotFound,
            };
        }

        var plugin = OidcPlugin.Instance;
        if (plugin is null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Plugin is not loaded." });
        }

        User? user = null;
        if (request.UserId is Guid userId && userId != Guid.Empty)
        {
            user = _users.GetUserById(userId);
            if (user is null)
            {
                return Conflict(new
                {
                    approved = false,
                    reason = "user-not-found",
                    message = "That Jellyfin user does not exist.",
                });
            }

            if (user.HasPermission(PermissionKind.IsDisabled))
            {
                return Conflict(new
                {
                    approved = false,
                    reason = "user-disabled",
                    message = "That Jellyfin account is disabled. Enable it first, or choose another one.",
                });
            }

            // An administrator account must not be linked to a person who is not
            // an administrator at the provider. Without this, approving a renamed
            // identity onto the administrator account would hand out admin access
            // through the approval click, bypassing the first-link guard.
            if (user.HasPermission(PermissionKind.IsAdministrator)
                && !AdminLinkGuard.ApprovalMayTargetAdministrator(entry.Groups, plugin.Configuration.AdminGroups))
            {
                _audit.Add("approval-refused", SafeText.Clean(entry.Username), "AdministratorNeedsAdminGroup");
                _log.LogWarning(
                    "OIDC approval onto administrator {User} refused: the request is not in an administrator group",
                    SafeText.Clean(user.Username));
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    approved = false,
                    reason = AdminLinkGuard.AdministratorNeedsAdminGroup,
                    message = "That account is a Jellyfin administrator, and this sign-in is not in an administrator group. "
                        + "Approving it would give the person administrator access. Add them to an administrator group at "
                        + "the provider first, or choose a different account.",
                });
            }
        }
        else if (request.CreateUser)
        {
            if (!plugin.Configuration.AllowCreatingNewUsers)
            {
                return BadRequest(new
                {
                    approved = false,
                    reason = "creating-disabled",
                    message = "Creating new Jellyfin users is turned off in the settings.",
                });
            }

            var name = SafeText.Clean(entry.Username, 128);
            if (string.IsNullOrEmpty(name) || name == "(no username)")
            {
                return BadRequest(new
                {
                    approved = false,
                    reason = "no-username",
                    message = "This request has no username to create an account from. Choose an existing user.",
                });
            }

            if (_users.GetUserByName(name) is not null)
            {
                return Conflict(new
                {
                    approved = false,
                    reason = "username-taken",
                    message = "A Jellyfin user with that name now exists. Choose it instead.",
                });
            }

            user = await _users.CreateUserAsync(name).ConfigureAwait(false);
            _audit.Add("user-created", SafeText.Clean(user.Username), "approval");
            _log.LogInformation("OIDC approval created Jellyfin user {User}", SafeText.Clean(user.Username));
        }
        else
        {
            return BadRequest(new
            {
                approved = false,
                reason = "no-user",
                message = "Choose a Jellyfin user or ask to create one.",
            });
        }

        cancellationToken.ThrowIfCancellationRequested();

        var linkResult = _links.Link(entry.Issuer, entry.Subject, user.Id, user.Username);
        if (linkResult is AccountLinkResult.UserLinkedToOtherSubject or AccountLinkResult.SubjectLinkedToOtherUser)
        {
            return Conflict(new
            {
                approved = false,
                reason = "already-linked",
                message = "That Jellyfin account is already linked to a different sign-in.",
            });
        }

        _pending.TryRemove(entry.Id, out _);
        _audit.Add("approval-approved", SafeText.Clean(user.Username), null);
        _log.LogInformation(
            "OIDC administrator approved the pending sign-in for {User}",
            SafeText.Clean(user.Username));

        return new JsonResult(new { approved = true, userId = user.Id, username = user.Username });
    }

    /// <summary>
    /// Rejects a pending first sign-in. Nothing is linked.
    /// </summary>
    /// <param name="request">The request id.</param>
    /// <returns>Whether a request was removed.</returns>
    [HttpPost("pending/reject")]
    public ActionResult RejectPending([FromBody] RejectRequest request)
    {
        if (request is null || request.Id is null || request.Id == Guid.Empty)
        {
            return BadRequest(new { rejected = false, message = "A request id is required." });
        }

        if (!_pending.TryRemove(request.Id.Value, out var entry) || entry is null)
        {
            return new JsonResult(new
            {
                rejected = false,
                reason = "not-found",
                message = "That request is no longer waiting.",
            })
            {
                StatusCode = StatusCodes.Status404NotFound,
            };
        }

        _audit.Add("approval-rejected", SafeText.Clean(entry.Username), null);
        _log.LogInformation(
            "OIDC administrator rejected the pending sign-in for {User}",
            SafeText.Clean(entry.Username));

        return new JsonResult(new { rejected = true });
    }

    /// <summary>
    /// Adds a link directly, so an administrator can pre-link accounts in bulk
    /// without waiting for each person's first sign-in.
    /// </summary>
    /// <param name="request">The issuer (optional), subject and Jellyfin user.</param>
    /// <returns>Whether the link was made.</returns>
    [HttpPost("link")]
    public ActionResult AddLink([FromBody] AddLinkRequest request)
    {
        var plugin = OidcPlugin.Instance;
        if (plugin is null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Plugin is not loaded." });
        }

        if (request is null
            || string.IsNullOrWhiteSpace(request.Subject)
            || request.UserId is null
            || request.UserId == Guid.Empty)
        {
            return BadRequest(new { linked = false, message = "A subject and a Jellyfin user are required." });
        }

        var issuer = OidcOptionsFactory.NormalizeIssuer(
            string.IsNullOrWhiteSpace(request.Issuer) ? plugin.Configuration.Issuer : request.Issuer);
        try
        {
            OidcOptionsFactory.ValidateIssuer(issuer);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { linked = false, message = ex.Message });
        }

        var subject = SafeText.Clean(request.Subject, 512);
        if (string.IsNullOrEmpty(subject))
        {
            return BadRequest(new { linked = false, message = "A subject is required." });
        }

        var user = _users.GetUserById(request.UserId.Value);
        if (user is null)
        {
            return new JsonResult(new
            {
                linked = false,
                reason = "user-not-found",
                message = "That Jellyfin user does not exist.",
            })
            {
                StatusCode = StatusCodes.Status404NotFound,
            };
        }

        // A direct link has no provider groups to check, so an administrator
        // account can only be linked after an explicit confirmation. Otherwise a
        // pasted subject id could silently give somebody administrator access.
        if (user.HasPermission(PermissionKind.IsAdministrator)
            && !AdminLinkGuard.DirectLinkMayTargetAdministrator(request.ConfirmAdministrator))
        {
            _audit.Add("link-refused", SafeText.Clean(user.Username), "AdministratorConfirmationRequired");
            _log.LogWarning(
                "OIDC direct link to administrator {User} refused: no explicit confirmation",
                SafeText.Clean(user.Username));
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                linked = false,
                reason = AdminLinkGuard.AdministratorConfirmationRequired,
                message = "That Jellyfin account is an administrator. Linking a provider identity to it gives that "
                    + "person administrator access. If you really mean to do that, confirm it on the page and try again.",
            });
        }

        var result = _links.Link(issuer, subject, user.Id, user.Username);
        if (result is AccountLinkResult.UserLinkedToOtherSubject or AccountLinkResult.SubjectLinkedToOtherUser)
        {
            return Conflict(new
            {
                linked = false,
                reason = "already-linked",
                message = "That account or identity is already linked to a different one.",
            });
        }

        if (result == AccountLinkResult.Linked)
        {
            _audit.Add("link-added", SafeText.Clean(user.Username), null);
            _log.LogInformation(
                "OIDC administrator linked {User} to a provider identity",
                SafeText.Clean(user.Username));
        }

        return new JsonResult(new
        {
            linked = true,
            issuer,
            userId = user.Id,
            username = user.Username,
            alreadyLinked = result == AccountLinkResult.AlreadyLinked,
        });
    }

    /// <summary>
    /// Gets the most recent audit entries.
    /// </summary>
    /// <returns>The entries, newest first.</returns>
    [HttpGet("audit")]
    public ActionResult GetAudit()
    {
        var entries = _audit.Recent(100)
            .Select(e => new { time = e.Time, @event = e.Event, user = e.User, detail = e.Detail })
            .ToArray();
        return new JsonResult(new { entries });
    }

    private static string[] CleanGroups(string[]? values) =>
        (values ?? Array.Empty<string>())
            .Select(v => (v ?? string.Empty).Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    /// <summary>
    /// Settings submitted by the admin page.
    /// </summary>
    public sealed class SaveRequest
    {
        /// <summary>Gets or sets the issuer.</summary>
        public string? Issuer { get; set; }

        /// <summary>Gets or sets the client id.</summary>
        public string? ClientId { get; set; }

        /// <summary>Gets or sets a new client secret (empty keeps the old one).</summary>
        public string? ClientSecret { get; set; }

        /// <summary>Gets or sets a value indicating whether to remove the stored secret.</summary>
        public bool ClearClientSecret { get; set; }

        /// <summary>Gets or sets the scopes.</summary>
        public string? Scopes { get; set; }

        /// <summary>Gets or sets the username claim.</summary>
        public string? UsernameClaim { get; set; }

        /// <summary>Gets or sets the groups claim.</summary>
        public string? GroupsClaim { get; set; }

        /// <summary>Gets or sets the allowed groups.</summary>
        public string[]? AllowedGroups { get; set; }

        /// <summary>Gets or sets the admin groups.</summary>
        public string[]? AdminGroups { get; set; }

        /// <summary>Gets or sets the button text.</summary>
        public string? ButtonText { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the sign-in button is added
        /// to the login page. Null keeps the current value.
        /// </summary>
        public bool? ShowLoginButton { get; set; }

        /// <summary>
        /// Gets or sets the first sign-in mode: <c>admin-approval</c> or
        /// <c>trust-username</c>. Null keeps the current value.
        /// </summary>
        public string? FirstSignInMode { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the administrator explicitly
        /// confirmed the unsafe trust-username first-sign-in mode. Required
        /// whenever that mode is being saved.
        /// </summary>
        public bool ConfirmUnsafeFirstSignIn { get; set; }

        /// <summary>Gets or sets a value indicating whether new users may be created.</summary>
        public bool AllowCreatingNewUsers { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether a missing email_verified claim
        /// refuses the sign-in. Null keeps the current value.
        /// </summary>
        public bool? RequireVerifiedEmail { get; set; }

        /// <summary>Gets or sets a value indicating whether cookies may skip the Secure flag.</summary>
        public bool? AllowInsecureCookies { get; set; }

        /// <summary>Gets or sets the public base URL override.</summary>
        public string? PublicBaseUrl { get; set; }
    }

    /// <summary>
    /// A pending-request approval.
    /// </summary>
    public sealed class ApproveRequest
    {
        /// <summary>Gets or sets the pending request id.</summary>
        public Guid? Id { get; set; }

        /// <summary>Gets or sets the Jellyfin user to link.</summary>
        public Guid? UserId { get; set; }

        /// <summary>Gets or sets a value indicating whether to create a user from the username claim.</summary>
        public bool CreateUser { get; set; }
    }

    /// <summary>
    /// A pending-request rejection.
    /// </summary>
    public sealed class RejectRequest
    {
        /// <summary>Gets or sets the pending request id.</summary>
        public Guid? Id { get; set; }
    }

    /// <summary>
    /// A direct link request.
    /// </summary>
    public sealed class AddLinkRequest
    {
        /// <summary>Gets or sets the issuer (empty uses the configured issuer).</summary>
        public string? Issuer { get; set; }

        /// <summary>Gets or sets the provider's subject identifier.</summary>
        public string? Subject { get; set; }

        /// <summary>Gets or sets the Jellyfin user id.</summary>
        public Guid? UserId { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the administrator explicitly
        /// confirmed linking to an administrator account. Required when the target
        /// account has the administrator flag.
        /// </summary>
        public bool ConfirmAdministrator { get; set; }
    }

    /// <summary>
    /// A link removal request.
    /// </summary>
    public sealed class UnlinkRequest
    {
        /// <summary>Gets or sets the issuer.</summary>
        public string? Issuer { get; set; }

        /// <summary>Gets or sets the subject.</summary>
        public string? Subject { get; set; }
    }

    /// <summary>
    /// A discovery test request.
    /// </summary>
    public sealed class TestRequest
    {
        /// <summary>Gets or sets the issuer to test.</summary>
        public string? Issuer { get; set; }
    }
}

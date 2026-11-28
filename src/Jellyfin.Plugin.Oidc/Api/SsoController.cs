using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Duende.IdentityModel.Client;
using Duende.IdentityModel.OidcClient;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Oidc.Auth;
using Jellyfin.Plugin.Oidc.Web;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Authentication;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.QuickConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Oidc.Api;

/// <summary>
/// The public sign-in and TV-link endpoints.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("sso")]
public class SsoController : ControllerBase
{
    private const string LoginCookie = "jellyfin_oidc_login";
    private const string SessionCookie = "jellyfin_oidc_session";
    private static readonly TimeSpan LoginLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(15);

    private readonly LoginStateStore _logins;
    private readonly SessionTokenService _sessionTokens;
    private readonly LinkRateLimits _rateLimits;
    private readonly SignInRateLimits _signInRateLimits;
    private readonly SignInService _signIn;
    private readonly IQuickConnect _quickConnect;
    private readonly IUserManager _users;
    private readonly AuditLog _audit;
    private readonly ILogger<SsoController> _log;

    /// <summary>
    /// Initializes a new instance of the <see cref="SsoController"/> class.
    /// </summary>
    /// <param name="logins">Pending login store.</param>
    /// <param name="sessionTokens">Signed cookie service.</param>
    /// <param name="rateLimits">Link rate limits.</param>
    /// <param name="signInRateLimits">Sign-in start rate limits.</param>
    /// <param name="signIn">Sign-in policy service.</param>
    /// <param name="quickConnect">Quick Connect service.</param>
    /// <param name="users">Jellyfin user manager (TV-link session re-checks).</param>
    /// <param name="audit">Audit log.</param>
    /// <param name="log">Logger.</param>
    public SsoController(
        LoginStateStore logins,
        SessionTokenService sessionTokens,
        LinkRateLimits rateLimits,
        SignInRateLimits signInRateLimits,
        SignInService signIn,
        IQuickConnect quickConnect,
        IUserManager users,
        AuditLog audit,
        ILogger<SsoController> log)
    {
        _logins = logins;
        _sessionTokens = sessionTokens;
        _rateLimits = rateLimits;
        _signInRateLimits = signInRateLimits;
        _signIn = signIn;
        _quickConnect = quickConnect;
        _users = users;
        _audit = audit;
        _log = log;
    }

    private static PluginConfiguration? Configuration => OidcPlugin.Instance?.Configuration;

    /// <summary>
    /// Starts a sign-in and redirects to the identity provider.
    /// </summary>
    /// <param name="returnUrl">Local path to return to afterwards.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A redirect to the provider.</returns>
    [HttpGet("start")]
    public async Task<IActionResult> Start([FromQuery] string? returnUrl, CancellationToken cancellationToken)
    {
        // Every start triggers provider discovery, so stop floods before the
        // first outbound request.
        if (!_signInRateLimits.PerIp.TryAcquire(ClientIp()))
        {
            _log.LogWarning("OIDC start rate limited");
            NoStore();
            return Html(StatusCodes.Status429TooManyRequests, Pages.Message(
                "Too many sign-in attempts",
                "This server is handling a lot of sign-in attempts from your network. Wait a minute and try again."));
        }

        var configuration = Configuration;
        if (configuration is null || !configuration.IsConfigured)
        {
            return Html(StatusCodes.Status503ServiceUnavailable, Pages.Message(
                "Single sign-on is not set up",
                "The server owner has not configured an identity provider yet."));
        }

        // The redirect URI must never be built from the request's Host header:
        // that is attacker-influenced. Sign-in cannot start until the public
        // base URL is set, and the message says so for the administrator.
        if (string.IsNullOrWhiteSpace(configuration.PublicBaseUrl))
        {
            _log.LogWarning("OIDC start refused: the public base URL is not set");
            return Html(StatusCodes.Status503ServiceUnavailable, Pages.Message(
                "Single sign-on needs one more setting",
                "The server owner must set the public base URL in the single sign-on settings before sign-in can start."));
        }

        var safeReturn = ReturnUrl.Normalize(returnUrl);
        try
        {
            var baseUrl = GetBaseUrl(configuration);
            var options = OidcOptionsFactory.Create(configuration, baseUrl + "/sso/callback");
            var client = new OidcClient(options);
            var nonce = Tokens.Random(32);
            var state = await client.PrepareLoginAsync(new Parameters { { "nonce", nonce } }, cancellationToken).ConfigureAwait(false);
            if (state.IsError || string.IsNullOrEmpty(state.StartUrl))
            {
                _log.LogWarning("OIDC start failed: {Error}", SafeText.Clean(state.Error, 64));
                return Html(StatusCodes.Status502BadGateway, Pages.Message(
                    "Could not start sign-in",
                    "The identity provider did not answer correctly. Ask the server owner to check the single sign-on settings."));
            }

            var handle = _logins.Add(new LoginStateEntry
            {
                State = state,
                Nonce = nonce,
                ReturnUrl = safeReturn,
                ExpiresAt = DateTimeOffset.UtcNow.Add(LoginLifetime),
            });

            if (handle is null)
            {
                _log.LogWarning("OIDC start refused: the pending-login store is full");
                NoStore();
                return Html(StatusCodes.Status503ServiceUnavailable, Pages.Message(
                    "The server is busy",
                    "Too many sign-ins are in progress right now. Wait a minute and try again."));
            }

            Response.Cookies.Append(LoginCookie, handle, CookieOptions(LoginLifetime));
            NoStore();
            return Redirect(state.StartUrl);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            _log.LogWarning("OIDC start error: {Type}", ex.GetType().Name);
            return Html(StatusCodes.Status502BadGateway, Pages.Message(
                "Could not reach the identity provider",
                "The identity provider is not reachable right now. Ask the server owner to check the single sign-on settings."));
        }
    }

    /// <summary>
    /// Provider callback. Renders a page that asks the server to finish the flow.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The completion page.</returns>
    [HttpGet("callback")]
    public IActionResult Callback(CancellationToken cancellationToken)
    {
        NoStore();
        var handle = Request.Cookies[LoginCookie];
        if (!_logins.TryGet(handle, out var entry))
        {
            return Html(StatusCodes.Status400BadRequest, Pages.Message(
                "Sign-in expired",
                "Your sign-in session expired or was already used. Please start again."));
        }

        var providerError = SafeText.Clean(Request.Query["error"].ToString(), 64);
        if (!string.IsNullOrEmpty(providerError))
        {
            _audit.Add("refused", null, "provider:" + providerError);
            _log.LogWarning("OIDC provider returned an error: {Error}", providerError);
            return Html(StatusCodes.Status403Forbidden, Pages.Message(
                "Sign-in was refused",
                "The identity provider did not complete the sign-in. Please try again."));
        }

        var state = Request.Query["state"].ToString();
        if (string.IsNullOrEmpty(state) || !string.Equals(state, entry.State.State, StringComparison.Ordinal))
        {
            _audit.Add("refused", null, RefusalReason.InvalidState.ToString());
            _log.LogWarning("OIDC callback state mismatch");
            return Html(StatusCodes.Status400BadRequest, Pages.Message(
                "Sign-in expired",
                "The sign-in response did not match this browser session. Please start again."));
        }

        if (string.IsNullOrEmpty(Request.Query["code"]))
        {
            return Html(StatusCodes.Status400BadRequest, Pages.Message(
                "Sign-in failed",
                "The identity provider did not return a sign-in code."));
        }

        entry.CallbackQuery = Request.QueryString.Value?.TrimStart('?');
        return Html(StatusCodes.Status200OK, Pages.Callback(handle!, entry.ReturnUrl));
    }

    /// <summary>
    /// Finishes a sign-in: exchanges the code, validates the tokens, applies the
    /// policy and returns a normal Jellyfin session token to the page.
    /// </summary>
    /// <param name="request">The browser details.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Session details as JSON, or a friendly refusal.</returns>
    [HttpPost("complete")]
    public async Task<IActionResult> Complete([FromBody] CompleteRequest request, CancellationToken cancellationToken)
    {
        NoStore();
        var configuration = Configuration;
        if (configuration is null || !configuration.IsConfigured)
        {
            return JsonError(StatusCodes.Status503ServiceUnavailable, "Single sign-on is not set up on this server.");
        }

        if (string.IsNullOrWhiteSpace(configuration.PublicBaseUrl))
        {
            return JsonError(
                StatusCodes.Status503ServiceUnavailable,
                "The server owner must set the public base URL in the single sign-on settings before sign-in can finish.");
        }

        var cookieHandle = Request.Cookies[LoginCookie];
        if (string.IsNullOrEmpty(request.Handle)
            || string.IsNullOrEmpty(cookieHandle)
            || !Tokens.FixedTimeEquals(request.Handle, cookieHandle))
        {
            return JsonError(StatusCodes.Status400BadRequest, RefusalMessages.Friendly(RefusalReason.InvalidState));
        }

        if (!_logins.TryTake(request.Handle, out var entry) || string.IsNullOrEmpty(entry.CallbackQuery))
        {
            return JsonError(StatusCodes.Status400BadRequest, RefusalMessages.Friendly(RefusalReason.InvalidState));
        }

        Response.Cookies.Delete(LoginCookie, new CookieOptions { Path = "/sso" });

        LoginResult result;
        OidcClient client;
        try
        {
            var baseUrl = GetBaseUrl(configuration);
            var options = OidcOptionsFactory.Create(configuration, baseUrl + "/sso/callback");
            client = new OidcClient(options);
            result = await client.ProcessResponseAsync(entry.CallbackQuery, entry.State, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never log the exception message: the callback query (and the
            // authorization code in it) can end up inside it.
            _log.LogWarning("OIDC token exchange failed: {Type}", ex.GetType().Name);
            _audit.Add("refused", null, RefusalReason.ProviderError.ToString());
            return JsonError(StatusCodes.Status403Forbidden, RefusalMessages.Friendly(RefusalReason.ProviderError));
        }

        if (result.IsError || result.User is null)
        {
            _log.LogWarning("OIDC token validation failed: {Error}", SafeText.Clean(result.Error, 64));
            _audit.Add("refused", null, RefusalReason.ProviderError.ToString());
            return JsonError(StatusCodes.Status403Forbidden, RefusalMessages.Friendly(RefusalReason.ProviderError));
        }

        var principal = result.User;
        var nonce = ClaimsReader.GetString(principal, "nonce");
        if (!string.Equals(nonce, entry.Nonce, StringComparison.Ordinal))
        {
            _log.LogWarning("OIDC nonce mismatch");
            _audit.Add("refused", null, RefusalReason.InvalidState.ToString());
            return JsonError(StatusCodes.Status403Forbidden, RefusalMessages.Friendly(RefusalReason.InvalidState));
        }

        var issuer = ClaimsReader.GetString(principal, "iss");
        if (!string.Equals(
                OidcOptionsFactory.NormalizeIssuer(issuer),
                OidcOptionsFactory.NormalizeIssuer(configuration.Issuer),
                StringComparison.OrdinalIgnoreCase))
        {
            _log.LogWarning("OIDC issuer mismatch");
            _audit.Add("refused", null, RefusalReason.ProviderError.ToString());
            return JsonError(StatusCodes.Status403Forbidden, RefusalMessages.Friendly(RefusalReason.ProviderError));
        }

        var username = ClaimsReader.GetString(principal, configuration.UsernameClaim);
        var subject = ClaimsReader.GetString(principal, "sub");
        var email = ClaimsReader.GetString(principal, "email");
        var groups = ClaimsReader.GetGroups(principal, configuration.GroupsClaim);
        var emailVerified = ClaimsReader.GetBoolean(principal, "email_verified");

        // Some providers only put profile claims in the userinfo response. Only
        // ask for it when something we need is missing.
        if ((string.IsNullOrWhiteSpace(username)
                || string.IsNullOrWhiteSpace(subject)
                || groups.Count == 0
                || emailVerified is null)
            && !string.IsNullOrEmpty(result.AccessToken))
        {
            try
            {
                var userInfo = await client.GetUserInfoAsync(result.AccessToken, cancellationToken).ConfigureAwait(false);
                if (!userInfo.IsError && userInfo.Claims is not null)
                {
                    username ??= ClaimsReader.GetString(userInfo.Claims, configuration.UsernameClaim);
                    subject ??= ClaimsReader.GetString(userInfo.Claims, "sub");
                    email ??= ClaimsReader.GetString(userInfo.Claims, "email");
                    if (groups.Count == 0)
                    {
                        groups = ClaimsReader.GetGroups(userInfo.Claims, configuration.GroupsClaim);
                    }

                    emailVerified ??= ClaimsReader.GetBoolean(userInfo.Claims, "email_verified");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogDebug("OIDC userinfo lookup failed: {Type}", ex.GetType().Name);
            }
        }

        var outcome = await _signIn.SignInAsync(
            OidcOptionsFactory.NormalizeIssuer(configuration.Issuer),
            subject,
            username,
            email,
            groups,
            emailVerified,
            SafeValue(request.DeviceId, Tokens.Random(12), 128),
            SafeValue(request.DeviceName, "Web Browser", 128),
            SafeValue(request.AppName, "Jellyfin Web", 128),
            SafeValue(request.AppVersion, "web", 64),
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            configuration,
            cancellationToken).ConfigureAwait(false);

        if (outcome.Pending)
        {
            return new JsonResult(new
            {
                pending = true,
                message = "Your sign-in is waiting for the server owner to approve it. You can try again once they have.",
            });
        }

        if (!outcome.Success || outcome.AuthenticationResult is null)
        {
            return JsonError(StatusCodes.Status403Forbidden, RefusalMessages.Friendly(outcome.Reason));
        }

        var auth = outcome.AuthenticationResult;
        var cookie = _sessionTokens.CreateCookie(auth.User.Id, auth.User.Name, DateTimeOffset.UtcNow, SessionLifetime);
        Response.Cookies.Append(SessionCookie, cookie, CookieOptions(SessionLifetime));

        return new JsonResult(new
        {
            accessToken = auth.AccessToken,
            serverId = auth.ServerId,
            user = new
            {
                id = auth.User.Id,
                name = auth.User.Name,
                serverId = auth.User.ServerId,
            },
            redirect = entry.ReturnUrl,
        });
    }

    /// <summary>
    /// The button script loaded by the web client's login page. The login
    /// button setting decides whether the script does anything.
    /// </summary>
    /// <returns>JavaScript.</returns>
    [HttpGet("login.js")]
    public IActionResult LoginScript()
    {
        NoStore();
        var configuration = Configuration;
        var enabled = configuration?.ShowLoginButton == true;
        var buttonText = string.IsNullOrWhiteSpace(configuration?.ButtonText)
            ? "Sign in with single sign-on"
            : configuration!.ButtonText;
        var linkBase = configuration?.PublicBaseUrl?.Trim().TrimEnd('/') ?? string.Empty;

        return new ContentResult
        {
            StatusCode = StatusCodes.Status200OK,
            Content = Pages.LoginScript(buttonText, enabled, linkBase),
            ContentType = "application/javascript; charset=utf-8",
        };
    }

    /// <summary>
    /// The TV-link page.
    /// </summary>
    /// <param name="code">Optional six-digit code to pre-fill.</param>
    /// <returns>HTML.</returns>
    [HttpGet("link")]
    public IActionResult Link([FromQuery] string? code)
    {
        NoStore();
        var configuration = Configuration!;
        var buttonText = string.IsNullOrWhiteSpace(configuration.ButtonText) ? "Sign in" : configuration.ButtonText;
        var safeCode = QuickConnectCode.Normalize(code);

        // The freshness check runs only when the signed-in form is rendered,
        // i.e. when a code could actually be shown. The unsigned sign-in page
        // carries any syntactically valid code through the provider but never
        // displays it, so an anonymous request cannot use this page to learn
        // whether a code exists: that would be an enumeration oracle for the
        // same one-click phishing vector this gate defends against.
        if (!TryGetSession(out var session))
        {
            return Html(StatusCodes.Status200OK, Pages.LinkSignIn(buttonText, safeCode));
        }

        // A code from ?code= is convenient for the app hand-off, but a link is
        // also what a phisher sends. Only pre-fill while the Quick Connect
        // request is young and still waiting; an old, unknown or already
        // approved code is dropped and the user has to type the code from the
        // device's screen. The age is checked again here, after a possible
        // OIDC round trip, so a slow sign-in also fails closed.
        var codeFromUrl = false;
        if (safeCode is not null)
        {
            var fresh = QuickConnectInspector.TryGetPendingRequest(_quickConnect, safeCode, out var pending)
                && pending is not null
                && !pending.Authenticated
                && QuickConnectInspector.IsFresh(
                    pending.DateAdded,
                    DateTime.UtcNow,
                    QuickConnectInspector.UrlCodeMaxAge);
            if (fresh)
            {
                codeFromUrl = true;
            }
            else
            {
                safeCode = null;
            }
        }

        return Html(
            StatusCodes.Status200OK,
            Pages.LinkForm(session, _sessionTokens.CreateCsrfToken(session), safeCode, codeFromUrl, buttonText));
    }

    /// <summary>
    /// Clears the link session.
    /// </summary>
    /// <returns>A redirect back to the link page.</returns>
    [HttpGet("link/logout")]
    public IActionResult LinkLogout()
    {
        Response.Cookies.Delete(SessionCookie, new CookieOptions { Path = "/sso" });
        return Redirect("/sso/link");
    }

    /// <summary>
    /// Looks up which device is waiting for a code, so the page can ask for
    /// confirmation. Read-only and rate limited.
    /// </summary>
    /// <param name="request">The code.</param>
    /// <returns>Device details as JSON.</returns>
    [HttpPost("link/lookup")]
    public IActionResult LinkLookup([FromBody] CodeRequest request)
    {
        NoStore();
        if (!TryGetSession(out var session))
        {
            return new JsonResult(new { found = false, message = "Please sign in first." }) { StatusCode = StatusCodes.Status401Unauthorized };
        }

        if (!AllowAttempt(session, out var limitMessage))
        {
            return new JsonResult(new { found = false, message = limitMessage }) { StatusCode = StatusCodes.Status429TooManyRequests };
        }

        var code = QuickConnectCode.Normalize(request.Code);
        if (code is null)
        {
            return new JsonResult(new { found = false, message = "Enter the 6-digit code shown on the TV." }) { StatusCode = StatusCodes.Status400BadRequest };
        }

        if (!QuickConnectInspector.TryGetPendingRequest(_quickConnect, code, out var pending) || pending is null)
        {
            return new JsonResult(new { found = false, message = "That code was not found or has expired. Check the TV and try again." });
        }

        var (ageSeconds, ageText) = QuickConnectInspector.DescribeAge(pending.DateAdded, DateTime.UtcNow);
        return new JsonResult(new
        {
            found = true,
            device = QuickConnectInspector.DescribeDevice(pending),
            deviceName = QuickConnectInspector.DescribeDeviceName(pending),
            appName = QuickConnectInspector.DescribeAppName(pending),
            ageSeconds,
            ageText,
            alreadyAuthorized = pending.Authenticated,
        });
    }

    /// <summary>
    /// Authorizes a Quick Connect code for the signed-in user.
    /// </summary>
    /// <param name="request">The code and CSRF token.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>An HTML result page.</returns>
    [HttpPost("link")]
    public async Task<IActionResult> LinkSubmit([FromForm] LinkRequest request, CancellationToken cancellationToken)
    {
        NoStore();
        if (!TryGetSession(out var session))
        {
            return Html(StatusCodes.Status401Unauthorized, Pages.Message(
                "Please sign in first",
                "Sign in again, then enter the code from your TV.",
                buttonText: "Sign in",
                buttonUrl: "/sso/start?returnUrl=" + Uri.EscapeDataString("/sso/link")));
        }

        if (!_sessionTokens.ValidateCsrfToken(session, request.Csrf))
        {
            return Html(StatusCodes.Status400BadRequest, Pages.LinkResult(false, "The form expired. Please reload the page and try again."));
        }

        if (!AllowAttempt(session, out var limitMessage))
        {
            return Html(StatusCodes.Status429TooManyRequests, Pages.LinkResult(false, limitMessage));
        }

        var code = QuickConnectCode.Normalize(request.Code);
        if (code is null)
        {
            return Html(StatusCodes.Status400BadRequest, Pages.LinkResult(false, "Enter the 6-digit code shown on the TV."));
        }

        var device = "your TV";
        if (QuickConnectInspector.TryGetPendingRequest(_quickConnect, code, out var pending) && pending is not null)
        {
            device = QuickConnectInspector.DescribeDevice(pending);
        }

        try
        {
            var ok = await _quickConnect.AuthorizeRequest(session.UserId, code).ConfigureAwait(false);
            if (!ok)
            {
                return Html(StatusCodes.Status200OK, Pages.LinkResult(false, "The server did not confirm the link. Try again from the TV."));
            }

            _audit.Add("tv-link", session.Username, device);
            _log.LogInformation("Quick Connect linked: user {User}, device {Device}", session.Username, device);
            return Html(StatusCodes.Status200OK, Pages.LinkResult(true, $"{device} is now signed in as {session.Username}. You can go back to the TV."));
        }
        catch (ResourceNotFoundException)
        {
            _audit.Add("tv-link-failed", session.Username, "code-not-found");
            _log.LogInformation("Quick Connect link failed for {User}: code not found or expired", session.Username);
            return Html(StatusCodes.Status200OK, Pages.LinkResult(false, "That code was not found or has expired. Check the TV for the current code and try again."));
        }
        catch (InvalidOperationException)
        {
            _audit.Add("tv-link-failed", session.Username, "already-authorized");
            return Html(StatusCodes.Status200OK, Pages.LinkResult(false, "That code has already been used. The TV should be signed in already."));
        }
        catch (AuthenticationException)
        {
            _audit.Add("tv-link-failed", session.Username, "quick-connect-disabled");
            return Html(StatusCodes.Status503ServiceUnavailable, Pages.LinkResult(false, "Quick Connect is disabled on this server. Ask the server owner to enable it."));
        }
        catch (Exception ex)
        {
            _log.LogWarning("Quick Connect link error: {Type}", ex.GetType().Name);
            _audit.Add("tv-link-failed", session.Username, "error");
            return Html(StatusCodes.Status200OK, Pages.LinkResult(false, "Something went wrong on the server. Try again."));
        }
    }

    /// <summary>
    /// Validates the signed TV-link cookie and re-reads the user: a cookie
    /// minted before the account was disabled or deleted must stop working
    /// immediately, not when its 15 minutes run out.
    /// </summary>
    /// <param name="session">The session when valid.</param>
    /// <returns>True when the cookie is valid and the user may still act.</returns>
    private bool TryGetSession(out LinkSession session)
    {
        if (!_sessionTokens.TryValidate(Request.Cookies[SessionCookie], DateTimeOffset.UtcNow, out session))
        {
            return false;
        }

        User? user = _users.GetUserById(session.UserId);
        if (user is null || user.HasPermission(PermissionKind.IsDisabled))
        {
            return false;
        }

        // The cookie's username may be stale after a rename; use the live one.
        session = session with { Username = user.Username };
        return true;
    }

    private bool AllowAttempt(LinkSession session, out string message)
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (!_rateLimits.PerUser.TryAcquire(session.UserId.ToString("D")))
        {
            message = "Too many attempts. Wait a few minutes and try again.";
            return false;
        }

        if (!_rateLimits.PerIp.TryAcquire(ip))
        {
            message = "Too many attempts from this network. Wait a few minutes and try again.";
            return false;
        }

        message = string.Empty;
        return true;
    }

    private static string GetBaseUrl(PluginConfiguration configuration)
    {
        // Never fall back to Request.Host: it is attacker-influenced and becomes
        // the redirect_uri sent to the provider. Callers refuse the request when
        // this setting is empty.
        var configured = configuration.PublicBaseUrl?.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(configured))
        {
            throw new InvalidOperationException("The public base URL is not set.");
        }

        if (!Uri.TryCreate(configured, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("The public base URL must be an absolute http(s) URL.");
        }

        return configured;
    }

    private string ClientIp() =>
        HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static string SafeValue(string? value, string fallback, int maxLength)
    {
        return SafeText.Clean(value, maxLength) ?? fallback;
    }

    private CookieOptions CookieOptions(TimeSpan lifetime) => new()
    {
        HttpOnly = true,

        // Always Secure unless an administrator explicitly opted into plain
        // HTTP for a local test server. Never derive this from Request.IsHttps:
        // behind a TLS-terminating proxy Jellyfin often sees plain HTTP.
        Secure = Configuration?.AllowInsecureCookies != true,
        SameSite = SameSiteMode.Lax,
        Path = "/sso",
        IsEssential = true,
        MaxAge = lifetime,
    };

    private void NoStore()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";
    }

    private IActionResult Html(int status, string html) =>
        new ContentResult { StatusCode = status, Content = html, ContentType = "text/html; charset=utf-8" };

    private IActionResult JsonError(int status, string message) =>
        new JsonResult(new { message }) { StatusCode = status };

    /// <summary>
    /// Body of the completion request.
    /// </summary>
    public sealed class CompleteRequest
    {
        /// <summary>Gets or sets the flow handle.</summary>
        public string? Handle { get; set; }

        /// <summary>Gets or sets the device id.</summary>
        public string? DeviceId { get; set; }

        /// <summary>Gets or sets the device name.</summary>
        public string? DeviceName { get; set; }

        /// <summary>Gets or sets the client name.</summary>
        public string? AppName { get; set; }

        /// <summary>Gets or sets the client version.</summary>
        public string? AppVersion { get; set; }
    }

    /// <summary>
    /// Body of a code lookup.
    /// </summary>
    public sealed class CodeRequest
    {
        /// <summary>Gets or sets the code.</summary>
        public string? Code { get; set; }
    }

    /// <summary>
    /// Form body of a link submission.
    /// </summary>
    public sealed class LinkRequest
    {
        /// <summary>Gets or sets the code.</summary>
        public string? Code { get; set; }

        /// <summary>Gets or sets the CSRF token.</summary>
        public string? Csrf { get; set; }
    }
}

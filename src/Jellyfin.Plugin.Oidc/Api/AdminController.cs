using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Oidc.Auth;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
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
    private readonly AuditLog _audit;
    private readonly ILogger<AdminController> _log;

    /// <summary>
    /// Initializes a new instance of the <see cref="AdminController"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="users">Jellyfin user manager (for link display).</param>
    /// <param name="links">Issuer+subject link store.</param>
    /// <param name="audit">Audit log.</param>
    /// <param name="log">Logger.</param>
    public AdminController(
        IHttpClientFactory httpClientFactory,
        IUserManager users,
        AccountLinkStore links,
        AuditLog audit,
        ILogger<AdminController> log)
    {
        _httpClientFactory = httpClientFactory;
        _users = users;
        _links = links;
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
        if (config.AllowedGroups.Length == 0)
        {
            warnings.Add("No allowed groups are configured: every sign-in will be refused.");
        }

        if (config.AllowInsecureCookies)
        {
            warnings.Add("Insecure cookies are enabled: only use this on a plain-HTTP test server.");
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

            return new JsonResult(new
            {
                ok = true,
                issuer = discoveredIssuer,
                authorizationEndpoint = Read("authorization_endpoint"),
                tokenEndpoint = Read("token_endpoint"),
                jwksUri = Read("jwks_uri"),
                userinfoEndpoint = Read("userinfo_endpoint"),
                scopesSupported = root.TryGetProperty("scopes_supported", out var scopes) && scopes.ValueKind == JsonValueKind.Array
                    ? scopes.EnumerateArray().Select(s => s.GetString()).ToArray()
                    : Array.Empty<string>(),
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

        var removed = _links.Unlink(request.Issuer.Trim(), request.Subject.Trim());
        if (removed is null)
        {
            return new JsonResult(new { removed = false });
        }

        _audit.Add("account-unlinked", SafeText.Clean(removed.Username), null);
        _log.LogInformation(
            "OIDC account link removed by an administrator: {User} on {Issuer}",
            SafeText.Clean(removed.Username),
            removed.Issuer);
        return new JsonResult(new { removed = true });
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

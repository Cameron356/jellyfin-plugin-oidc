using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Oidc.Auth;
using MediaBrowser.Common.Api;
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
    private readonly AuditLog _audit;
    private readonly ILogger<AdminController> _log;

    /// <summary>
    /// Initializes a new instance of the <see cref="AdminController"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="audit">Audit log.</param>
    /// <param name="log">Logger.</param>
    public AdminController(IHttpClientFactory httpClientFactory, AuditLog audit, ILogger<AdminController> log)
    {
        _httpClientFactory = httpClientFactory;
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

        var config = plugin.Configuration;
        config.Issuer = issuer;
        config.ClientId = clientId;
        if (request.ClearClientSecret)
        {
            config.ClientSecret = string.Empty;
        }
        else if (!string.IsNullOrWhiteSpace(request.ClientSecret))
        {
            config.ClientSecret = request.ClientSecret.Trim();
        }

        config.Scopes = (request.Scopes ?? string.Empty).Trim();
        if (config.Scopes.Length == 0)
        {
            config.Scopes = "openid profile email";
        }

        config.UsernameClaim = usernameClaim;
        config.GroupsClaim = groupsClaim;
        config.AllowedGroups = CleanGroups(request.AllowedGroups);
        config.AdminGroups = CleanGroups(request.AdminGroups);
        config.ButtonText = string.IsNullOrWhiteSpace(request.ButtonText) ? "Sign in with single sign-on" : request.ButtonText.Trim();
        config.AllowCreatingNewUsers = request.AllowCreatingNewUsers;
        config.PublicBaseUrl = publicBaseUrl;

        plugin.UpdateConfiguration(config);
        _log.LogInformation("OIDC settings updated by an administrator");

        var warnings = new List<string>();
        if (config.AllowedGroups.Length == 0)
        {
            warnings.Add("No allowed groups are configured: every sign-in will be refused.");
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
            return new JsonResult(new { ok = false, error = "Could not load the discovery document: " + ex.Message });
        }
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

        /// <summary>Gets or sets the public base URL override.</summary>
        public string? PublicBaseUrl { get; set; }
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

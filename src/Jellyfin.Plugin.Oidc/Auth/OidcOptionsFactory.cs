using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using Duende.IdentityModel.OidcClient;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// Builds the Duende OIDC client options from plugin settings.
/// </summary>
public static class OidcOptionsFactory
{
    /// <summary>
    /// Creates the options for one authorization flow.
    /// </summary>
    /// <param name="configuration">Plugin configuration.</param>
    /// <param name="redirectUri">The absolute callback URI.</param>
    /// <param name="backchannelHandler">Optional HTTP handler (tests).</param>
    /// <returns>The options.</returns>
    public static OidcClientOptions Create(PluginConfiguration configuration, string redirectUri, HttpMessageHandler? backchannelHandler = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (string.IsNullOrWhiteSpace(redirectUri))
        {
            throw new ArgumentException("A redirect URI is required.", nameof(redirectUri));
        }

        var issuer = NormalizeIssuer(configuration.Issuer);
        ValidateIssuer(issuer);

        var scopes = ParseScopes(configuration.Scopes);
        if (!scopes.Contains("openid", StringComparer.Ordinal))
        {
            scopes.Insert(0, "openid");
        }

        var options = new OidcClientOptions
        {
            Authority = issuer,
            ClientId = (configuration.ClientId ?? string.Empty).Trim(),
            ClientSecret = string.IsNullOrWhiteSpace(configuration.ClientSecret) ? null : configuration.ClientSecret,
            Scope = string.Join(' ', scopes),
            RedirectUri = redirectUri,
            LoadProfile = false,
            FilterClaims = false,
            IdentityTokenValidator = new JwksIdentityTokenValidator(),
        };

        if (string.IsNullOrWhiteSpace(options.ClientId))
        {
            throw new InvalidOperationException("No OIDC client id is configured.");
        }

        if (backchannelHandler is not null)
        {
            options.BackchannelHandler = backchannelHandler;
        }

        // Duende refuses plain HTTP by default. Allow it only for loopback and
        // private-network issuers (self-hosting / testing); everything else must
        // use HTTPS.
        options.Policy.Discovery.RequireHttps = issuer.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        options.Policy.Discovery.ValidateIssuerName = true;
        options.Policy.Discovery.ValidateEndpoints = true;
        options.Policy.ValidateTokenIssuerName = true;
        options.Policy.RequireIdentityTokenSignature = true;

        return options;
    }

    /// <summary>
    /// Trims whitespace and a trailing slash.
    /// </summary>
    /// <param name="issuer">Raw issuer value.</param>
    /// <returns>The normalized issuer.</returns>
    public static string NormalizeIssuer(string? issuer) => (issuer ?? string.Empty).Trim().TrimEnd('/');

    /// <summary>
    /// Validates the issuer URL and its scheme.
    /// </summary>
    /// <param name="issuer">Normalized issuer.</param>
    public static void ValidateIssuer(string issuer)
    {
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("The OIDC issuer is not a valid absolute URL.");
        }

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            throw new InvalidOperationException("The OIDC issuer must use HTTPS (or HTTP on a loopback/private address for testing).");
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !IsLoopbackOrPrivate(uri.Host))
        {
            throw new InvalidOperationException("The OIDC issuer must use HTTPS. Plain HTTP is only accepted for loopback or private-network addresses.");
        }
    }

    /// <summary>
    /// Whether a host is loopback or on a private network.
    /// </summary>
    /// <param name="host">Host name or IP literal.</param>
    /// <returns>True for loopback/private hosts.</returns>
    public static bool IsLoopbackOrPrivate(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!IPAddress.TryParse(host.Trim('[', ']'), out var address))
        {
            return false;
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6LinkLocal
                || (address.GetAddressBytes()[0] & 0xFE) == 0xFC;
        }

        return false;
    }

    /// <summary>
    /// Splits a scope string.
    /// </summary>
    /// <param name="scopes">Space separated scopes.</param>
    /// <returns>A mutable list of distinct scopes.</returns>
    public static List<string> ParseScopes(string? scopes)
    {
        if (string.IsNullOrWhiteSpace(scopes))
        {
            return new List<string> { "openid" };
        }

        return scopes
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Duende.IdentityModel.OidcClient;
using Duende.IdentityModel.OidcClient.Results;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// Validates the ID token signature against the provider's JWKS and checks
/// issuer, audience and lifetime. Duende's OIDC client deliberately ships no
/// validator, so this supplies one.
/// </summary>
public sealed class JwksIdentityTokenValidator : IIdentityTokenValidator
{
    private static readonly string[] AllowedAlgorithms =
    {
        SecurityAlgorithms.RsaSha256,
        SecurityAlgorithms.RsaSha384,
        SecurityAlgorithms.RsaSha512,
        SecurityAlgorithms.RsaSsaPssSha256,
        SecurityAlgorithms.RsaSsaPssSha384,
        SecurityAlgorithms.RsaSsaPssSha512,
        SecurityAlgorithms.EcdsaSha256,
        SecurityAlgorithms.EcdsaSha384,
        SecurityAlgorithms.EcdsaSha512,
    };

    /// <inheritdoc />
    public async Task<IdentityTokenValidationResult> ValidateAsync(
        string identityToken,
        OidcClientOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(identityToken))
        {
            return Error("missing_identity_token");
        }

        var provider = options.ProviderInformation;
        if (provider is null || string.IsNullOrWhiteSpace(provider.IssuerName))
        {
            return Error("missing_provider_information");
        }

        var keys = LoadSigningKeys(provider.KeySet?.RawData);
        if (keys.Count == 0)
        {
            return Error("missing_signing_keys");
        }

        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = provider.IssuerName,
            ValidateAudience = true,
            ValidAudience = options.ClientId,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = keys,
            ValidAlgorithms = AllowedAlgorithms,
            ClockSkew = options.ClockSkew,
            NameClaimType = "name",
            RoleClaimType = "role",
        };

        var handler = new JsonWebTokenHandler { MapInboundClaims = false };
        try
        {
            var result = await handler.ValidateTokenAsync(identityToken, parameters).ConfigureAwait(false);
            if (!result.IsValid || result.ClaimsIdentity is null)
            {
                return Error(result.Exception?.GetType().Name ?? "invalid_token");
            }

            return new IdentityTokenValidationResult
            {
                User = new ClaimsPrincipal(result.ClaimsIdentity),
                SignatureAlgorithm = (result.SecurityToken as JsonWebToken)?.Alg ?? string.Empty,
            };
        }
        catch (Exception ex)
        {
            return Error(ex.GetType().Name);
        }
    }

    private static IReadOnlyList<SecurityKey> LoadSigningKeys(string? jwksJson)
    {
        if (string.IsNullOrWhiteSpace(jwksJson))
        {
            return Array.Empty<SecurityKey>();
        }

        try
        {
            return new JsonWebKeySet(jwksJson)
                .GetSigningKeys()
                .Where(key => key is not null)
                .ToList();
        }
        catch (Exception)
        {
            return Array.Empty<SecurityKey>();
        }
    }

    private static IdentityTokenValidationResult Error(string error) =>
        new() { Error = error };
}

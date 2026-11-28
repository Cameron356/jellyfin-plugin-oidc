using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Duende.IdentityModel.OidcClient;
using Jellyfin.Plugin.Oidc.Auth;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Jellyfin.Plugin.Oidc.Tests;

public class JwksIdentityTokenValidatorTests
{
    private const string Issuer = "https://issuer.example.com";
    private const string ClientId = "test-client";

    private static readonly RSA Rsa = RSA.Create(2048);
    private static readonly RsaSecurityKey SigningKey = new(Rsa) { KeyId = "test-key" };

    private static string Jwks(RSA? rsa = null, string kid = "test-key")
    {
        var parameters = (rsa ?? Rsa).ExportParameters(false);
        var document = new
        {
            keys = new[]
            {
                new
                {
                    kty = "RSA",
                    kid = kid,
                    use = "sig",
                    alg = "RS256",
                    n = Tokens.Base64Url(parameters.Modulus!),
                    e = Tokens.Base64Url(parameters.Exponent!),
                },
            },
        };
        return JsonSerializer.Serialize(document);
    }

    private static OidcClientOptions Options(TimeSpan? skew = null) => new()
    {
        ClientId = ClientId,
        ClockSkew = skew ?? TimeSpan.FromMinutes(5),
        ProviderInformation = new ProviderInformation
        {
            IssuerName = Issuer,
            KeySet = new Duende.IdentityModel.Jwk.JsonWebKeySet { RawData = Jwks() },
        },
    };

    private static string Token(
        string issuer = Issuer,
        string audience = ClientId,
        DateTime? expires = null,
        SecurityKey? key = null)
    {
        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = now,
            NotBefore = now.AddMinutes(-1),
            Expires = expires ?? now.AddMinutes(5),
            Claims = new Dictionary<string, object>
            {
                { "sub", "alice" },
                { "preferred_username", "alice" },
                { "nonce", "expected-nonce" },
            },
            SigningCredentials = new SigningCredentials(key ?? SigningKey, SecurityAlgorithms.RsaSha256),
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    [Fact]
    public async Task Valid_token_is_accepted_and_claims_are_readable()
    {
        var result = await new JwksIdentityTokenValidator().ValidateAsync(Token(), Options());

        Assert.False(result.IsError);
        Assert.Equal("alice", ClaimsReader.GetString(result.User, "preferred_username"));
        Assert.Equal("expected-nonce", ClaimsReader.GetString(result.User, "nonce"));
        Assert.Equal("RS256", result.SignatureAlgorithm);
    }

    [Fact]
    public async Task Wrong_issuer_is_rejected()
    {
        var result = await new JwksIdentityTokenValidator().ValidateAsync(Token(issuer: "https://evil.example.com"), Options());

        Assert.True(result.IsError);
    }

    [Fact]
    public async Task Wrong_audience_is_rejected()
    {
        var result = await new JwksIdentityTokenValidator().ValidateAsync(Token(audience: "someone-else"), Options());

        Assert.True(result.IsError);
    }

    [Fact]
    public async Task Expired_token_is_rejected()
    {
        var result = await new JwksIdentityTokenValidator().ValidateAsync(
            Token(expires: DateTime.UtcNow.AddMinutes(-10)),
            Options(TimeSpan.Zero));

        Assert.True(result.IsError);
    }

    [Fact]
    public async Task Token_signed_with_another_key_is_rejected()
    {
        using var other = RSA.Create(2048);
        var otherKey = new RsaSecurityKey(other) { KeyId = "test-key" };

        var result = await new JwksIdentityTokenValidator().ValidateAsync(Token(key: otherKey), Options());

        Assert.True(result.IsError);
    }

    [Fact]
    public async Task Tampered_token_is_rejected()
    {
        var parts = Token().Split('.');
        var payload = Tokens.FromBase64Url(parts[1]);
        var text = System.Text.Encoding.UTF8.GetString(payload).Replace("alice", "mallory", StringComparison.Ordinal);
        var tampered = parts[0] + "." + Tokens.Base64Url(text) + "." + parts[2];

        var result = await new JwksIdentityTokenValidator().ValidateAsync(tampered, Options());

        Assert.True(result.IsError);
    }

    [Fact]
    public async Task Missing_keys_are_rejected()
    {
        var options = Options();
        options.ProviderInformation.KeySet = new Duende.IdentityModel.Jwk.JsonWebKeySet { RawData = "{\"keys\":[]}" };

        var result = await new JwksIdentityTokenValidator().ValidateAsync(Token(), options);

        Assert.True(result.IsError);
    }

    [Fact]
    public async Task Missing_provider_information_is_rejected()
    {
        var options = Options();
        options.ProviderInformation = null!;

        var result = await new JwksIdentityTokenValidator().ValidateAsync(Token(), options);

        Assert.True(result.IsError);
    }
}

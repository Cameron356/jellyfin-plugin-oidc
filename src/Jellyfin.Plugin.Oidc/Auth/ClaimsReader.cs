using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// Reads the handful of claims the plugin needs, tolerating the different
/// shapes providers use (single values, repeated claims, JSON arrays).
/// </summary>
public static class ClaimsReader
{
    /// <summary>
    /// Gets the first non-empty value of a claim.
    /// </summary>
    /// <param name="principal">The claims principal.</param>
    /// <param name="claimType">The claim name.</param>
    /// <returns>The value, or null.</returns>
    public static string? GetString(ClaimsPrincipal? principal, string claimType) =>
        GetString(principal?.Claims, claimType);

    /// <summary>
    /// Gets the first non-empty value of a claim.
    /// </summary>
    /// <param name="claims">The claims.</param>
    /// <param name="claimType">The claim name.</param>
    /// <returns>The value, or null.</returns>
    public static string? GetString(IEnumerable<Claim>? claims, string claimType)
    {
        if (claims is null || string.IsNullOrWhiteSpace(claimType))
        {
            return null;
        }

        return claims
            .Where(c => string.Equals(c.Type, claimType, StringComparison.Ordinal))
            .Select(c => c.Value)
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
    }

    /// <summary>
    /// Gets a claim parsed as a boolean. Missing claims return null.
    /// </summary>
    /// <param name="principal">The claims principal.</param>
    /// <param name="claimType">The claim name.</param>
    /// <returns>True, false, or null when absent/unparseable.</returns>
    public static bool? GetBoolean(ClaimsPrincipal? principal, string claimType) =>
        GetBoolean(principal?.Claims, claimType);

    /// <summary>
    /// Gets a claim parsed as a boolean. Missing claims return null.
    /// </summary>
    /// <param name="claims">The claims.</param>
    /// <param name="claimType">The claim name.</param>
    /// <returns>True, false, or null when absent/unparseable.</returns>
    public static bool? GetBoolean(IEnumerable<Claim>? claims, string claimType)
    {
        var value = GetString(claims, claimType);
        if (value is null)
        {
            return null;
        }

        return bool.TryParse(value.Trim(), out var parsed) ? parsed : null;
    }

    /// <summary>
    /// Gets all groups named by a claim. Supports repeated claims, JSON arrays,
    /// and plain single values.
    /// </summary>
    /// <param name="principal">The claims principal.</param>
    /// <param name="claimType">The claim name.</param>
    /// <returns>The distinct group names.</returns>
    public static IReadOnlyList<string> GetGroups(ClaimsPrincipal? principal, string claimType) =>
        GetGroups(principal?.Claims, claimType);

    /// <summary>
    /// Gets all groups named by a claim. Supports repeated claims, JSON arrays,
    /// and plain single values.
    /// </summary>
    /// <param name="claims">The claims.</param>
    /// <param name="claimType">The claim name.</param>
    /// <returns>The distinct group names.</returns>
    public static IReadOnlyList<string> GetGroups(IEnumerable<Claim>? claims, string claimType)
    {
        var result = new List<string>();
        if (claims is null || string.IsNullOrWhiteSpace(claimType))
        {
            return result;
        }

        foreach (var raw in claims
                     .Where(c => string.Equals(c.Type, claimType, StringComparison.Ordinal))
                     .Select(c => c.Value))
        {
            foreach (var value in Expand(raw))
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    result.Add(value.Trim());
                }
            }
        }

        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<string> Expand(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            yield break;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
        {
            string[]? parsed = null;
            try
            {
                parsed = JsonSerializer.Deserialize<string[]>(trimmed);
            }
            catch (JsonException)
            {
                // Fall through and treat it as a plain string.
            }

            if (parsed is not null)
            {
                foreach (var item in parsed)
                {
                    yield return item;
                }

                yield break;
            }
        }

        yield return trimmed;
    }
}

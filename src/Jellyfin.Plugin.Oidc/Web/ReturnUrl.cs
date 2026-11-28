using System;
using System.Linq;

namespace Jellyfin.Plugin.Oidc.Web;

/// <summary>
/// Validates the local path the browser returns to after sign-in. The value
/// ends up in a script block, so anything that could break out of it is
/// rejected before it gets there.
/// </summary>
public static class ReturnUrl
{
    /// <summary>
    /// The page used when the requested return path is missing or not safe.
    /// </summary>
    public const string Fallback = "/web/index.html";

    /// <summary>
    /// Characters that are never accepted in a return path. Quotes, angle
    /// brackets and ampersands are rejected so that the value cannot end the
    /// surrounding HTML or script context, whatever serializer is used later.
    /// </summary>
    public static readonly char[] RejectedCharacters = { '<', '>', '"', '\'', '&' };

    /// <summary>
    /// Accepts only an absolute, local path and falls back otherwise.
    /// </summary>
    /// <remarks>
    /// Percent-encoded slashes and backslashes are rejected anywhere in the
    /// value: some consumer that decodes before resolving could otherwise turn
    /// <c>/%2f%2fevil.example</c> into a scheme-relative URL. Today's browsers
    /// do not, but the guard must not depend on that.
    /// </remarks>
    /// <param name="returnUrl">The requested path.</param>
    /// <returns>A safe local path.</returns>
    public static string Normalize(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            return Fallback;
        }

        var value = returnUrl.Trim();
        if (value.Length > 512
            || value[0] != '/'
            || value.StartsWith("//", StringComparison.Ordinal)
            || value.Contains('\\')
            || value.Contains("%2f", StringComparison.OrdinalIgnoreCase)
            || value.Contains("%5c", StringComparison.OrdinalIgnoreCase)
            || value.IndexOfAny(RejectedCharacters) >= 0
            || value.Any(char.IsControl))
        {
            return Fallback;
        }

        return value;
    }
}

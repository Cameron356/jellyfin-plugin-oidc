using System.Linq;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// The six-digit code Jellyfin shows on a device that is waiting for Quick
/// Connect approval.
/// </summary>
public static class QuickConnectCode
{
    /// <summary>
    /// Accepts only a six-digit ASCII number, trimmed. Anything else becomes
    /// <c>null</c>, so a value from a query string can never be echoed into a
    /// page unchanged.
    /// </summary>
    /// <param name="value">The value to check.</param>
    /// <returns>The normalized code, or null.</returns>
    public static string? Normalize(string? value)
    {
        var code = (value ?? string.Empty).Trim();
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            return null;
        }

        return code;
    }
}

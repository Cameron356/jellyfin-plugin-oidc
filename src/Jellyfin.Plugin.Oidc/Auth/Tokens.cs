using System;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// Small helpers for opaque random values.
/// </summary>
public static class Tokens
{
    /// <summary>
    /// Creates a URL-safe random token.
    /// </summary>
    /// <param name="bytes">Entropy in bytes (32 is a good default).</param>
    /// <returns>Base64url text without padding.</returns>
    public static string Random(int bytes = 32)
    {
        var buffer = RandomNumberGenerator.GetBytes(bytes);
        return Base64Url(buffer);
    }

    /// <summary>
    /// Base64url-encodes bytes without padding.
    /// </summary>
    /// <param name="bytes">Bytes to encode.</param>
    /// <returns>Base64url text.</returns>
    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// Decodes base64url text (padding optional).
    /// </summary>
    /// <param name="value">Base64url text.</param>
    /// <returns>The bytes.</returns>
    public static byte[] FromBase64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2:
                padded += "==";
                break;
            case 3:
                padded += "=";
                break;
        }

        return Convert.FromBase64String(padded);
    }

    /// <summary>
    /// Encodes a UTF-8 string as base64url.
    /// </summary>
    /// <param name="value">The text.</param>
    /// <returns>Base64url text.</returns>
    public static string Base64Url(string value) => Base64Url(Encoding.UTF8.GetBytes(value));

    /// <summary>
    /// Compares two secret strings without returning early on the first
    /// differing character. The values are hashed first so the comparison is
    /// over a fixed number of bytes.
    /// </summary>
    /// <param name="left">First value.</param>
    /// <param name="right">Second value.</param>
    /// <returns>True when both are non-null and equal.</returns>
    public static bool FixedTimeEquals(string? left, string? right)
    {
        if (left is null || right is null)
        {
            return false;
        }

        var leftHash = SHA256.HashData(Encoding.UTF8.GetBytes(left));
        var rightHash = SHA256.HashData(Encoding.UTF8.GetBytes(right));
        return CryptographicOperations.FixedTimeEquals(leftHash, rightHash);
    }
}

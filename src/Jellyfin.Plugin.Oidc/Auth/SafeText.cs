using System;
using System.Globalization;
using System.Text;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// Makes attacker-controlled text (provider usernames, error codes, device
/// names) safe to write to logs and the audit view. Control characters and
/// other invisible formatting characters are what forge or disguise log lines.
/// </summary>
public static class SafeText
{
    /// <summary>
    /// Trims a value, replaces control and invisible formatting characters with
    /// spaces and caps the length.
    /// </summary>
    /// <param name="value">The raw value.</param>
    /// <param name="maxLength">Maximum length to keep (at least 1).</param>
    /// <returns>The cleaned value, or null when nothing printable is left.</returns>
    public static string? Clean(string? value, int maxLength = 128)
    {
        if (value is null || maxLength < 1)
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(trimmed.Length, maxLength));
        foreach (var character in trimmed)
        {
            if (builder.Length >= maxLength)
            {
                break;
            }

            builder.Append(IsInvisible(character) ? ' ' : character);
        }

        var cleaned = builder.ToString().Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    /// <summary>
    /// Whether a character should never reach a log line or a single-line table
    /// cell (control characters, bidi overrides, line/paragraph separators).
    /// </summary>
    /// <param name="character">The character.</param>
    /// <returns>True when the character is invisible or a line break.</returns>
    public static bool IsInvisible(char character)
    {
        if (char.IsControl(character))
        {
            return true;
        }

        return CharUnicodeInfo.GetUnicodeCategory(character) is
            UnicodeCategory.Format or
            UnicodeCategory.LineSeparator or
            UnicodeCategory.ParagraphSeparator or
            UnicodeCategory.Surrogate;
    }
}

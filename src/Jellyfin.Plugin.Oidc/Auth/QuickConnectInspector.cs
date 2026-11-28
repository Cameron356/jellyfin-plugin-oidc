using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using MediaBrowser.Controller.QuickConnect;
using MediaBrowser.Model.QuickConnect;

namespace Jellyfin.Plugin.Oidc.Auth;

/// <summary>
/// Reads the pending Quick Connect request for a code, so the link page can show
/// which device is asking. The public <see cref="IQuickConnect"/> API only looks
/// requests up by secret, so this peeks at the manager's internal code map and
/// degrades gracefully if that ever changes.
/// </summary>
public static class QuickConnectInspector
{
    private static readonly ConcurrentDictionary<Type, FieldInfo?> FieldCache = new();

    /// <summary>
    /// Tries to find the pending request for a code.
    /// </summary>
    /// <param name="quickConnect">The Quick Connect service.</param>
    /// <param name="code">The 6-digit code.</param>
    /// <param name="result">The pending request.</param>
    /// <returns>True when found.</returns>
    public static bool TryGetPendingRequest(IQuickConnect quickConnect, string code, out QuickConnectResult? result)
    {
        result = null;
        if (quickConnect is null || string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        try
        {
            var field = FieldCache.GetOrAdd(
                quickConnect.GetType(),
                type => type.GetField("_currentRequests", BindingFlags.Instance | BindingFlags.NonPublic));

            if (field?.GetValue(quickConnect) is not IDictionary requests || !requests.Contains(code))
            {
                return false;
            }

            result = requests[code] as QuickConnectResult;
            return result is not null;
        }
        catch (Exception)
        {
            // Reflection is best effort; the link still works without it.
            return false;
        }
    }

    /// <summary>
    /// A short, safe description of the requesting device.
    /// </summary>
    /// <param name="request">The pending request.</param>
    /// <returns>For example "Living Room TV (Jellyfin Android TV)".</returns>
    public static string DescribeDevice(QuickConnectResult request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = Clean(request.DeviceName);
        var app = Clean(request.AppName);
        if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(app))
        {
            return "a device";
        }

        if (string.IsNullOrEmpty(app))
        {
            return name!;
        }

        return string.IsNullOrEmpty(name) ? app! : $"{name} ({app})";
    }

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= 60 ? trimmed : trimmed[..60];
    }
}

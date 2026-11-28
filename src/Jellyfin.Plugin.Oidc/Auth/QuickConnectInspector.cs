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
    /// <summary>
    /// A code that arrived in a URL is only pre-filled while its Quick Connect
    /// request is this young. Older (or unknown-age) codes must be typed from
    /// the device's screen, so a link someone was sent cannot be approved with
    /// one click.
    /// </summary>
    public static readonly TimeSpan UrlCodeMaxAge = TimeSpan.FromMinutes(3);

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
        var name = SafeText.Clean(request.DeviceName, 60);
        var app = SafeText.Clean(request.AppName, 60);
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

    /// <summary>
    /// The device name alone, cleaned for display.
    /// </summary>
    /// <param name="request">The pending request.</param>
    /// <returns>The name, or "unknown device".</returns>
    public static string DescribeDeviceName(QuickConnectResult request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SafeText.Clean(request.DeviceName, 60) ?? "unknown device";
    }

    /// <summary>
    /// The app name alone, cleaned for display.
    /// </summary>
    /// <param name="request">The pending request.</param>
    /// <returns>The app name, or "unknown app".</returns>
    public static string DescribeAppName(QuickConnectResult request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SafeText.Clean(request.AppName, 60) ?? "unknown app";
    }

    /// <summary>
    /// How old a pending Quick Connect request is. The age is unknown when
    /// Jellyfin did not record a usable creation time (or the clock moved back
    /// implausibly far), and callers must then fail closed.
    /// </summary>
    /// <param name="dateAdded">The request's creation time (UTC).</param>
    /// <param name="now">The current UTC time.</param>
    /// <returns>The age in whole seconds (null when unknown) and display text.</returns>
    public static (int? Seconds, string Text) DescribeAge(DateTime dateAdded, DateTime now)
    {
        if (dateAdded == default)
        {
            return (null, "Requested at an unknown time.");
        }

        // Jellyfin writes DateTime.UtcNow. A value without a kind is treated as
        // UTC rather than as the server's local time: guessing local time could
        // make an old request look fresh.
        var added = dateAdded.Kind == DateTimeKind.Utc
            ? dateAdded
            : DateTime.SpecifyKind(dateAdded, DateTimeKind.Utc);

        var seconds = (now - added).TotalSeconds;
        if (double.IsNaN(seconds) || seconds < -60)
        {
            // A request "from the future" by more than a minute is not something
            // we can reason about; do not offer the one-click pre-fill.
            return (null, "Requested at an unknown time.");
        }

        if (seconds < 0)
        {
            seconds = 0;
        }

        var whole = (int)Math.Floor(seconds);
        return (whole, FormatAge(whole));
    }

    /// <summary>
    /// Whether a request is young enough to pre-fill from a URL. Unknown ages
    /// are never fresh.
    /// </summary>
    /// <param name="dateAdded">The request's creation time (UTC).</param>
    /// <param name="now">The current UTC time.</param>
    /// <param name="maxAge">The maximum age to accept.</param>
    /// <returns>True when the age is known and within the limit.</returns>
    public static bool IsFresh(DateTime dateAdded, DateTime now, TimeSpan maxAge)
    {
        var (seconds, _) = DescribeAge(dateAdded, now);
        return seconds is not null && seconds.Value <= Math.Floor(maxAge.TotalSeconds);
    }

    private static string FormatAge(int seconds)
    {
        if (seconds < 5)
        {
            return "Requested just now";
        }

        if (seconds < 60)
        {
            return $"Requested {seconds} second{(seconds == 1 ? string.Empty : "s")} ago";
        }

        var minutes = seconds / 60;
        return minutes == 1
            ? "Requested 1 minute ago"
            : $"Requested {minutes} minutes ago";
    }
}

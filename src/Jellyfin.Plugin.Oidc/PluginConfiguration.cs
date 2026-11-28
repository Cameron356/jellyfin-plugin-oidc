using System;
using System.Xml.Serialization;
using Jellyfin.Plugin.Oidc.Auth;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Oidc;

/// <summary>
/// Plugin configuration. These are the only settings; nothing about a specific
/// deployment is compiled into the plugin.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the OIDC issuer URL (the discovery base URL).
    /// </summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the OIDC client id.
    /// </summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the optional OIDC client secret. Empty means a public client.
    /// </summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the requested scopes, space separated.
    /// </summary>
    public string Scopes { get; set; } = "openid profile email";

    /// <summary>
    /// Gets or sets the claim that carries the username.
    /// </summary>
    public string UsernameClaim { get; set; } = "preferred_username";

    /// <summary>
    /// Gets or sets the claim that carries group membership.
    /// </summary>
    public string GroupsClaim { get; set; } = "groups";

    /// <summary>
    /// Gets or sets the groups allowed to sign in. Empty refuses everybody.
    /// </summary>
    public string[] AllowedGroups { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Gets or sets the groups that grant the Jellyfin administrator flag.
    /// </summary>
    public string[] AdminGroups { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Gets or sets the login button text.
    /// </summary>
    public string ButtonText { get; set; } = "Sign in with single sign-on";

    /// <summary>
    /// Gets or sets a value indicating whether the plugin adds its sign-in
    /// button to the web client's login page. Off by default. The button
    /// navigates to the provider in a browser and uses a Quick Connect
    /// hand-off inside app shells, so the app itself ends up signed in.
    /// </summary>
    public bool ShowLoginButton { get; set; }

    /// <summary>
    /// Gets or sets what happens on an identity's first sign-in (no stored
    /// link). Admin approval is the safe default: nothing is linked until an
    /// administrator chooses the Jellyfin account.
    /// </summary>
    public FirstSignInMode FirstSignInMode { get; set; } = Auth.FirstSignInMode.AdminApproval;

    /// <summary>
    /// Gets or sets a value indicating whether unknown usernames may be created.
    /// </summary>
    public bool AllowCreatingNewUsers { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a missing email_verified claim
    /// refuses the sign-in. On by default; turn it off only for providers that
    /// never send the claim.
    /// </summary>
    public bool RequireVerifiedEmail { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether cookies may be sent without the
    /// Secure flag. Off by default: it exists only for plain-HTTP test servers,
    /// because the TV-link page needs HTTPS in production.
    /// </summary>
    public bool AllowInsecureCookies { get; set; }

    /// <summary>
    /// Gets or sets an optional public base URL used to build redirect URIs
    /// (for example when Jellyfin sits behind a reverse proxy).
    /// </summary>
    public string PublicBaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the minimum settings are present.
    /// </summary>
    [XmlIgnore]
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Issuer) && !string.IsNullOrWhiteSpace(ClientId);
}

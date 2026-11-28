using System;
using System.Collections.Generic;
using Jellyfin.Plugin.Oidc.Auth;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Oidc;

/// <summary>
/// The OIDC single sign-on plugin.
/// </summary>
public class OidcPlugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    private static readonly Guid PluginId = Guid.Parse("5b0f2c6e-8a41-4d3b-9d7a-2f1c9e4b7a10");

    /// <summary>
    /// Initializes a new instance of the <see cref="OidcPlugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">Jellyfin application paths.</param>
    /// <param name="xmlSerializer">Jellyfin XML serializer.</param>
    public OidcPlugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>
    /// Gets the plugin instance.
    /// </summary>
    public static OidcPlugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "OIDC";

    /// <inheritdoc />
    public override Guid Id => PluginId;

    /// <inheritdoc />
    public override string Description => "Sign in with any OpenID Connect provider, with optional Quick Connect linking for TVs.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return new[]
        {
            new PluginPageInfo
            {
                Name = Name,
                DisplayName = "Single sign-on (OIDC)",
                EmbeddedResourcePath = $"{GetType().Namespace}.Web.configpage.html",
            },
            new PluginPageInfo
            {
                Name = Name + ".js",
                EmbeddedResourcePath = $"{GetType().Namespace}.Web.config.js",
            },
        };
    }
}

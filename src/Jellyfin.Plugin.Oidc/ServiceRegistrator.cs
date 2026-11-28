using System.IO;
using Jellyfin.Plugin.Oidc.Auth;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Oidc;

/// <summary>
/// Registers the plugin's services. Jellyfin 12 instantiates this type with a
/// parameterless constructor, so it must stay a separate class from the plugin.
/// </summary>
public class ServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<AuditLog>();
        serviceCollection.AddSingleton<LoginStateStore>();
        serviceCollection.AddSingleton<LinkRateLimits>();
        serviceCollection.AddSingleton<SignInService>();
        serviceCollection.AddSingleton(sp =>
        {
            var paths = sp.GetRequiredService<IApplicationPaths>();
            var directory = Path.Combine(paths.PluginConfigurationsPath, "oidc");
            return SessionTokenService.LoadOrCreate(directory);
        });
    }
}

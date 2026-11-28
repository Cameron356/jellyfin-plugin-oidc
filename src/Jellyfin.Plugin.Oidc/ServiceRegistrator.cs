using System.IO;
using Jellyfin.Plugin.Oidc.Auth;
using Jellyfin.Plugin.Oidc.Web;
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
        serviceCollection.AddSingleton<SignInRateLimits>();
        serviceCollection.AddSingleton<PendingRequestStore>();
        serviceCollection.AddSingleton<SignInService>();
        serviceCollection.AddHostedService<LoginButtonRegistrationService>();
        serviceCollection.AddSingleton(sp =>
        {
            var paths = sp.GetRequiredService<IApplicationPaths>();
            return AccountLinkStore.LoadOrCreate(PluginDirectory(paths));
        });
        serviceCollection.AddSingleton(sp =>
        {
            var paths = sp.GetRequiredService<IApplicationPaths>();
            return SessionTokenService.LoadOrCreate(PluginDirectory(paths));
        });
    }

    private static string PluginDirectory(IApplicationPaths paths) =>
        Path.Combine(paths.PluginConfigurationsPath, "oidc");
}

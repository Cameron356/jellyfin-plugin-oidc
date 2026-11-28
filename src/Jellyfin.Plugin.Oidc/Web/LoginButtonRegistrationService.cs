using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Oidc.Web;

/// <summary>
/// Registers the login-page script with File Transformation shortly after
/// startup. Plugin startup order is not guaranteed, so this retries for a
/// minute: File Transformation may be constructed after this plugin.
/// </summary>
public sealed class LoginButtonRegistrationService : IHostedService, IDisposable
{
    private const int MaxAttempts = 30;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    private readonly ILogger<LoginButtonRegistrationService> _log;
    private readonly CancellationTokenSource _stop = new();
    private Task? _task;

    /// <summary>
    /// Initializes a new instance of the <see cref="LoginButtonRegistrationService"/> class.
    /// </summary>
    /// <param name="log">Logger.</param>
    public LoginButtonRegistrationService(ILogger<LoginButtonRegistrationService> log)
    {
        _log = log;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _task = Task.Run(() => RegisterAsync(), CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stop.Cancel();
        if (_task is not null)
        {
            await Task.WhenAny(_task, Task.Delay(TimeSpan.FromSeconds(2), cancellationToken)).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _stop.Dispose();

    private async Task RegisterAsync()
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            var plugin = OidcPlugin.Instance;
            if (plugin is not null)
            {
                if (!plugin.Configuration.ShowLoginButton)
                {
                    // Nothing to do now. Saving the setting retries immediately.
                    return;
                }

                if (LoginButton.TryRegister(_log))
                {
                    return;
                }
            }

            try
            {
                await Task.Delay(RetryDelay, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (OidcPlugin.Instance?.Configuration.ShowLoginButton == true && !LoginButton.IsRegistered)
        {
            _log.LogWarning(
                "The login-page button is enabled but File Transformation was not found after {Seconds} seconds. "
                + "Install File Transformation and restart Jellyfin, or add <script src=\"/sso/login.js\" defer></script> "
                + "to web/index.html.",
                (int)(RetryDelay.TotalSeconds * MaxAttempts));
        }
    }
}

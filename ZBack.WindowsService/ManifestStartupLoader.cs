using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZBack.Core;

namespace ZBack.WindowsService;

public sealed class ManifestStartupLoader(ILogger<ManifestStartupLoader> logger, BackupInventory inventory) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var settingsPath = ZBackPaths.GetSettingsPath();
        try
        {
            var settings = await SettingsLoader.LoadAsync(settingsPath, cancellationToken);
            if (!SettingsLoader.IsBackupConfigured(settings))
            {
                logger.LogInformation("Backup setup is incomplete; skipping startup manifest download");
                return;
            }
            await inventory.RefreshAsync(settings, cancellationToken);
            logger.LogInformation("Downloaded backup catalog and root manifests before starting the backup worker");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Could not download backup manifests at startup; the dashboard will retry on request");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

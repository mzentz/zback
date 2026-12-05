using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZBack.Core;

namespace ZBack.WindowsService;

public sealed class DailyBackupWorker(ILogger<DailyBackupWorker> logger, ILoggerFactory loggerFactory, BackupInventory inventory) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var firstRun = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var settingsPath = ZBackPaths.GetSettingsPath();
                var settings = await SettingsLoader.LoadAsync(settingsPath, stoppingToken);
                if (!SettingsLoader.IsBackupConfigured(settings))
                {
                    logger.LogInformation("Backup setup is incomplete; waiting for dashboard configuration");
                    await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
                    continue;
                }
                if (!firstRun || settings.Schedule.RunOnStartup)
                {
                    await RunBackupAsync(settings, stoppingToken);
                }

                firstRun = false;
                if (settings.Schedule.RepeatSeconds > 0)
                {
                    logger.LogInformation("Next development backup is in {Seconds} seconds", settings.Schedule.RepeatSeconds);
                    await Task.Delay(TimeSpan.FromSeconds(settings.Schedule.RepeatSeconds), stoppingToken);
                    continue;
                }

                var nextRun = GetNextRun(settings.Schedule.DailyTimeLocal);
                logger.LogInformation("Next backup is scheduled for {NextRun}", nextRun);
                await Task.Delay(nextRun - DateTimeOffset.Now, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Backup run failed; retrying schedule evaluation in five minutes");
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            }
        }
    }

    private async Task RunBackupAsync(BackupSettings settings, CancellationToken stoppingToken)
    {
        var scanner = new FolderScanner(loggerFactory.CreateLogger<FolderScanner>());
        var engine = new BackupEngine(scanner, loggerFactory.CreateLogger<BackupEngine>());
        var summary = await engine.SyncAsync(settings, stoppingToken);
        await inventory.RefreshAsync(settings, stoppingToken);
        logger.LogInformation("Backup completed: {Roots} roots, {Uploads} new versions, {Deletions} deletions", summary.RootsProcessed, summary.UploadedFiles, summary.NewlyDeleted);
    }

    private static DateTimeOffset GetNextRun(string timeValue)
    {
        if (!TimeOnly.TryParse(timeValue, out var time))
        {
            throw new InvalidOperationException("schedule.dailyTimeLocal must be a local time in HH:mm format.");
        }

        var now = DateTimeOffset.Now;
        var candidate = new DateTimeOffset(now.Year, now.Month, now.Day, time.Hour, time.Minute, 0, now.Offset);
        return candidate > now ? candidate : candidate.AddDays(1);
    }
}

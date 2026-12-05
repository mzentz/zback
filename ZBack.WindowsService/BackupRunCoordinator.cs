using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZBack.Core;

namespace ZBack.WindowsService;

/// <summary>
/// Serializes scheduled and user-requested backup runs and retains the status of the
/// latest run for the local dashboard.
/// </summary>
public sealed class BackupRunCoordinator(
    ILogger<BackupRunCoordinator> logger,
    ILoggerFactory loggerFactory,
    BackupInventory inventory,
    IHostApplicationLifetime applicationLifetime) : IBackupRunCoordinator
{
    private readonly SemaphoreSlim _runLock = new(1, 1);
    private readonly object _statusLock = new();
    private BackupRunStatus _status = BackupRunStatus.Idle;
    private long _runId;

    public BackupRunStatus GetStatus()
    {
        lock (_statusLock)
        {
            return _status;
        }
    }

    public bool TryStartNow()
    {
        if (!_runLock.Wait(0))
        {
            return false;
        }

        var runId = Interlocked.Increment(ref _runId);
        SetStatus(new BackupRunStatus("queued", true, 0, null, "Backup requested", DateTimeOffset.UtcNow, null, null, null));
        _ = Task.Run(() => RunRequestedAsync(runId));
        return true;
    }

    public async Task RunScheduledAsync(BackupSettings settings, CancellationToken cancellationToken)
    {
        if (!await _runLock.WaitAsync(0, cancellationToken))
        {
            logger.LogInformation("A backup is already running; scheduled run will not start another one");
            return;
        }

        var runId = Interlocked.Increment(ref _runId);
        try
        {
            await ExecuteAsync(runId, settings, "Scheduled backup", cancellationToken);
        }
        finally
        {
            _runLock.Release();
        }
    }

    private async Task RunRequestedAsync(long runId)
    {
        try
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(applicationLifetime.ApplicationStopping);
            var settings = await SettingsLoader.LoadAsync(ZBackPaths.GetSettingsPath(), cancellation.Token);
            if (!SettingsLoader.IsBackupConfigured(settings))
            {
                SetStatus(new BackupRunStatus(
                    "failed", false, 0, null,
                    "Backup setup is incomplete.", _status.StartedUtc, DateTimeOffset.UtcNow, null,
                    "Configure an Azure connection string and at least one source folder before running a backup."));
                return;
            }

            await ExecuteAsync(runId, settings, "Manual backup", cancellation.Token);
        }
        catch (OperationCanceledException) when (applicationLifetime.ApplicationStopping.IsCancellationRequested)
        {
            SetStatus(new BackupRunStatus("cancelled", false, _status.PercentComplete, _status.CurrentSource, "Service is stopping", _status.StartedUtc, DateTimeOffset.UtcNow, null, null));
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Manual backup run failed");
            SetStatus(new BackupRunStatus("failed", false, _status.PercentComplete, _status.CurrentSource, "Backup failed", _status.StartedUtc, DateTimeOffset.UtcNow, null, exception.Message));
        }
        finally
        {
            _runLock.Release();
        }
    }

    private async Task ExecuteAsync(long runId, BackupSettings settings, string label, CancellationToken cancellationToken)
    {
        var startedUtc = DateTimeOffset.UtcNow;
        SetStatus(new BackupRunStatus("running", true, 0, null, $"{label}: initializing", startedUtc, null, null, null));
        try
        {
            var scanner = new FolderScanner(loggerFactory.CreateLogger<FolderScanner>());
            var engine = new BackupEngine(scanner, loggerFactory.CreateLogger<BackupEngine>());
            var progress = new InlineProgress<BackupSyncProgress>(value => ReportProgress(runId, value));
            var summary = await engine.SyncAsync(settings, cancellationToken, progress);

            SetStatus(new BackupRunStatus("running", true, 99, null, $"{label}: refreshing dashboard", startedUtc, null, summary, null));
            await inventory.RefreshAsync(settings, cancellationToken);
            SetStatus(new BackupRunStatus("completed", false, 100, null, "Backup completed", startedUtc, DateTimeOffset.UtcNow, summary, null));
            logger.LogInformation("{Label} completed: {Roots} roots, {Uploads} new versions, {Deletions} deletions", label, summary.RootsProcessed, summary.UploadedFiles, summary.NewlyDeleted);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStatus(new BackupRunStatus("cancelled", false, _status.PercentComplete, _status.CurrentSource, "Backup cancelled", startedUtc, DateTimeOffset.UtcNow, null, null));
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "{Label} failed", label);
            SetStatus(new BackupRunStatus("failed", false, _status.PercentComplete, _status.CurrentSource, "Backup failed", startedUtc, DateTimeOffset.UtcNow, null, exception.Message));
            throw;
        }
    }

    private void ReportProgress(long runId, BackupSyncProgress progress)
    {
        var totalPercent = progress.SourceCount == 0
            ? 0
            : (progress.SourceIndex * 100 + progress.SourcePercentComplete) / progress.SourceCount;
        lock (_statusLock)
        {
            if (runId != _runId || !_status.IsRunning)
            {
                return;
            }

            _status = _status with
            {
                PercentComplete = Math.Clamp(totalPercent, 0, 98),
                CurrentSource = progress.SourcePath,
                Message = progress.Phase,
            };
        }
    }

    private void SetStatus(BackupRunStatus status)
    {
        lock (_statusLock)
        {
            _status = status;
        }
    }

    private sealed class InlineProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }
}

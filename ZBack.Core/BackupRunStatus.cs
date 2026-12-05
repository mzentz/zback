namespace ZBack.Core;

/// <summary>Describes the single backup run currently known to this host.</summary>
public sealed record BackupRunStatus(
    string State,
    bool IsRunning,
    int PercentComplete,
    string? CurrentSource,
    string? Message,
    DateTimeOffset? StartedUtc,
    DateTimeOffset? CompletedUtc,
    SyncSummary? Summary,
    string? Error)
{
    public static BackupRunStatus Idle { get; } = new("idle", false, 0, null, null, null, null, null, null);
}

/// <summary>Host-level control and monitoring contract used by the local dashboard.</summary>
public interface IBackupRunCoordinator
{
    BackupRunStatus GetStatus();

    bool TryStartNow();
}

/// <summary>Progress emitted by the backup engine while a configured source is being synchronized.</summary>
public sealed record BackupSyncProgress(
    string SourcePath,
    int SourceIndex,
    int SourceCount,
    int SourcePercentComplete,
    string Phase);

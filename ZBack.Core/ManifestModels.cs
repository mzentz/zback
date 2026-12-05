namespace ZBack.Core;

public sealed class BackupCatalog
{
    public int FormatVersion { get; init; } = 1;
    public string MachineName { get; set; } = string.Empty;
    public string ContainerName { get; set; } = string.Empty;
    public List<string> MachineNameHistory { get; init; } = [];
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<BackupRootSummary> Roots { get; init; } = [];
}

public sealed class BackupRootSummary
{
    public string Id { get; init; } = string.Empty;
    public string SourcePath { get; set; } = string.Empty;
    public long ActiveFileBytes { get; set; }
    public int ActiveFileCount { get; set; }
    public bool Paused { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
}

public sealed class RootManifest
{
    public int FormatVersion { get; init; } = 1;
    public string RootId { get; init; } = string.Empty;
    public string SourcePath { get; set; } = string.Empty;
    public string MachineName { get; set; } = string.Empty;
    public string ContainerName { get; set; } = string.Empty;
    public List<string> MachineNameHistory { get; init; } = [];
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public Dictionary<string, ManifestEntry> Entries { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ManifestEntry
{
    public string Kind { get; init; } = "file";
    public bool Active { get; set; } = true;
    public DateTimeOffset? DeletedUtc { get; set; }
    public long Size { get; set; }
    public DateTimeOffset LastWriteUtc { get; set; }
    public List<FileVersion> Versions { get; init; } = [];
}

public sealed class FileVersion
{
    public string ChecksumSha256 { get; init; } = string.Empty;
    public string BlobName { get; init; } = string.Empty;
    public long Size { get; init; }
    public DateTimeOffset RecordedUtc { get; init; }
}

public sealed class BackupHistory
{
    public int FormatVersion { get; init; } = 1;
    public List<BackupRun> Runs { get; init; } = [];
}

public sealed class BackupRun
{
    public DateTimeOffset StartedUtc { get; init; }
    public DateTimeOffset CompletedUtc { get; init; }
    public int RootsProcessed { get; init; }
    public int UploadedFiles { get; init; }
    public int NewlyDeleted { get; init; }
    public long ActiveBytes { get; init; }
}

public sealed record ScannedFile(string RelativePath, long Size, DateTimeOffset LastWriteUtc, string ChecksumSha256, string FullPath);
public sealed record ScanResult(IReadOnlyList<string> Directories, IReadOnlyList<ScannedFile> Files, bool Completed);

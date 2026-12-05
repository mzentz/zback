using Microsoft.Extensions.Logging;

namespace ZBack.Core;

public sealed record SyncSummary(int RootsProcessed, int UploadedFiles, int NewlyDeleted, long ActiveBytes);

public sealed class BackupEngine(FolderScanner scanner, ILogger<BackupEngine> logger)
{
    public async Task<SyncSummary> SyncAsync(BackupSettings settings, CancellationToken cancellationToken)
    {
        SettingsLoader.EnsureBackupConfigured(settings);
        var startedUtc = DateTimeOffset.UtcNow;
        var machineName = Environment.MachineName;
        var containerName = SettingsLoader.GetContainerName(settings.Storage);
        var store = new AzureBlobStore(
            SettingsLoader.GetConnectionString(settings.Storage),
            containerName,
            SettingsLoader.GetAccessTier(settings.Storage));
        await store.InitializeAsync(cancellationToken);

        var catalog = await store.GetJsonAsync<BackupCatalog>("manifests/catalog.json", cancellationToken) ?? new BackupCatalog();
        RecordMachineIdentity(catalog, machineName, containerName);
        var priorRoots = catalog.Roots.ToDictionary(root => root.Id, StringComparer.OrdinalIgnoreCase);
        var summaries = new List<BackupRootSummary>();
        var uploaded = 0;
        var deleted = 0;

        foreach (var source in settings.Sources)
        {
            if (source.Paused)
            {
                var sourcePath = Path.GetFullPath(source.Path);
                var rootId = Hashing.StableId(sourcePath);
                if (priorRoots.TryGetValue(rootId, out var priorRoot))
                {
                    priorRoot.Paused = true;
                    summaries.Add(priorRoot);
                }
                else
                {
                    summaries.Add(new BackupRootSummary
                    {
                        Id = rootId,
                        SourcePath = sourcePath,
                        Paused = true,
                        UpdatedUtc = DateTimeOffset.UtcNow,
                    });
                }

                logger.LogInformation("Backup is paused for {SourcePath}", sourcePath);
                continue;
            }

            var result = await SyncRootAsync(source, settings, store, machineName, containerName, cancellationToken);
            summaries.Add(result.Summary);
            uploaded += result.UploadedFiles;
            deleted += result.NewlyDeleted;
        }

        catalog.Roots.Clear();
        catalog.Roots.AddRange(summaries.OrderBy(summary => summary.SourcePath, StringComparer.OrdinalIgnoreCase));
        catalog.UpdatedUtc = DateTimeOffset.UtcNow;
        await store.PutJsonAsync("manifests/catalog.json", catalog, cancellationToken);

        var summary = new SyncSummary(summaries.Count, uploaded, deleted, summaries.Sum(summary => summary.ActiveFileBytes));
        await RecordRunAsync(store, startedUtc, summary, cancellationToken);
        return summary;
    }

    private async Task<RootSyncResult> SyncRootAsync(
        SourceSettings source,
        BackupSettings settings,
        AzureBlobStore store,
        string machineName,
        string containerName,
        CancellationToken cancellationToken)
    {
        var sourcePath = Path.GetFullPath(source.Path);
        var rootId = Hashing.StableId(sourcePath);
        var manifestName = $"manifests/roots/{rootId}.json";
        var manifest = await store.GetJsonAsync<RootManifest>(manifestName, cancellationToken) ?? new RootManifest { RootId = rootId, SourcePath = sourcePath };
        manifest.SourcePath = sourcePath;
        RecordMachineIdentity(manifest, machineName, containerName);
        var scan = await scanner.ScanAsync(source, settings.GlobalExclude, cancellationToken);
        if (!scan.Completed)
        {
            throw new InvalidOperationException($"Scan of '{sourcePath}' was incomplete. No changes were written to protect existing backups.");
        }

        var observed = new HashSet<string>(scan.Directories, StringComparer.OrdinalIgnoreCase);
        observed.UnionWith(scan.Files.Select(file => file.RelativePath));
        var stale = manifest.Entries
            .Where(pair => pair.Value.Active && !observed.Contains(pair.Key))
            .Select(pair => pair.Key)
            .ToList();
        EnsureDeletionIsSafe(
            manifest,
            stale,
            settings.Retention.MassDeletionThresholdPercent,
            settings.Retention.MassDeletionMinimumFiles,
            sourcePath);

        var uploaded = 0;
        foreach (var directory in scan.Directories)
        {
            if (!manifest.Entries.TryGetValue(directory, out var entry) || entry.Kind != "directory")
            {
                entry = new ManifestEntry { Kind = "directory" };
                manifest.Entries[directory] = entry;
            }

            entry.Active = true;
            entry.DeletedUtc = null;
            entry.LastWriteUtc = DateTimeOffset.UtcNow;
        }

        foreach (var file in scan.Files)
        {
            if (!manifest.Entries.TryGetValue(file.RelativePath, out var entry) || entry.Kind != "file")
            {
                entry = new ManifestEntry { Kind = "file" };
                manifest.Entries[file.RelativePath] = entry;
            }

            var currentVersion = entry.Versions.LastOrDefault();
            if (currentVersion is null || !string.Equals(currentVersion.ChecksumSha256, file.ChecksumSha256, StringComparison.Ordinal))
            {
                var blobName = $"data/{rootId}/{Hashing.EncodePath(file.RelativePath)}/{file.ChecksumSha256}";
                await store.UploadFileIfMissingAsync(blobName, file.FullPath, cancellationToken);
                entry.Versions.Add(new FileVersion
                {
                    ChecksumSha256 = file.ChecksumSha256,
                    BlobName = blobName,
                    Size = file.Size,
                    RecordedUtc = DateTimeOffset.UtcNow,
                });
                uploaded++;
                logger.LogInformation("Backed up {FilePath}", file.FullPath);
            }

            entry.Active = true;
            entry.DeletedUtc = null;
            entry.Size = file.Size;
            entry.LastWriteUtc = file.LastWriteUtc;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var path in stale)
        {
            var entry = manifest.Entries[path];
            entry.Active = false;
            entry.DeletedUtc = now;
            logger.LogInformation("Marked deleted: {SourcePath}", Path.Combine(sourcePath, path));
        }

        await ApplyRetentionAsync(manifest, settings.Retention.DeletedAndPreviousVersionDays, store, cancellationToken);
        manifest.UpdatedUtc = now;
        await store.PutJsonAsync(manifestName, manifest, cancellationToken);

        var activeFiles = manifest.Entries.Values.Where(entry => entry.Active && entry.Kind == "file").ToList();
        return new RootSyncResult(
            new BackupRootSummary
            {
                Id = rootId,
                SourcePath = sourcePath,
                ActiveFileCount = activeFiles.Count,
                ActiveFileBytes = activeFiles.Sum(file => file.Size),
                Paused = false,
                UpdatedUtc = manifest.UpdatedUtc,
            },
            uploaded,
            stale.Count);
    }

    private static void EnsureDeletionIsSafe(RootManifest manifest, IReadOnlyCollection<string> stale, int threshold, int minimumFiles, string sourcePath)
    {
        var activeFiles = manifest.Entries.Count(pair => pair.Value.Active && pair.Value.Kind == "file");
        var deletedFiles = stale.Count(path => manifest.Entries[path].Kind == "file");
        if (activeFiles > 0 && deletedFiles >= minimumFiles && deletedFiles * 100 >= activeFiles * threshold)
        {
            throw new InvalidOperationException($"Refusing to process {deletedFiles} deleted files from '{sourcePath}' ({deletedFiles * 100.0 / activeFiles:F1}%). This meets the configured mass-deletion threshold of {threshold}% and minimum deletion count of {minimumFiles}.");
        }
    }

    private static async Task ApplyRetentionAsync(RootManifest manifest, int retentionDays, AzureBlobStore store, CancellationToken cancellationToken)
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-retentionDays);
        foreach (var pair in manifest.Entries.ToList())
        {
            var entry = pair.Value;
            var deleteWholeEntry = !entry.Active && entry.DeletedUtc < cutoff;
            var versionsToDelete = deleteWholeEntry
                ? entry.Versions.ToList()
                : entry.Versions.Take(Math.Max(0, entry.Versions.Count - 1)).Where(version => version.RecordedUtc < cutoff).ToList();

            foreach (var version in versionsToDelete)
            {
                await store.DeleteIfExistsAsync(version.BlobName, cancellationToken);
                entry.Versions.Remove(version);
            }

            if (deleteWholeEntry)
            {
                manifest.Entries.Remove(pair.Key);
            }
        }
    }

    private static async Task RecordRunAsync(AzureBlobStore store, DateTimeOffset startedUtc, SyncSummary summary, CancellationToken cancellationToken)
    {
        var history = await store.GetJsonAsync<BackupHistory>("manifests/history.json", cancellationToken) ?? new BackupHistory();
        history.Runs.Insert(0, new BackupRun
        {
            StartedUtc = startedUtc,
            CompletedUtc = DateTimeOffset.UtcNow,
            RootsProcessed = summary.RootsProcessed,
            UploadedFiles = summary.UploadedFiles,
            NewlyDeleted = summary.NewlyDeleted,
            ActiveBytes = summary.ActiveBytes,
        });

        if (history.Runs.Count > 250)
        {
            history.Runs.RemoveRange(250, history.Runs.Count - 250);
        }

        await store.PutJsonAsync("manifests/history.json", history, cancellationToken);
    }

    private static void RecordMachineIdentity(BackupCatalog catalog, string machineName, string containerName)
    {
        catalog.MachineName = machineName;
        catalog.ContainerName = containerName;
        AddMachineName(catalog.MachineNameHistory, machineName);
    }

    private static void RecordMachineIdentity(RootManifest manifest, string machineName, string containerName)
    {
        manifest.MachineName = machineName;
        manifest.ContainerName = containerName;
        AddMachineName(manifest.MachineNameHistory, machineName);
    }

    private static void AddMachineName(List<string> history, string machineName)
    {
        if (!history.Contains(machineName, StringComparer.OrdinalIgnoreCase))
        {
            history.Add(machineName);
        }
    }

    private sealed record RootSyncResult(BackupRootSummary Summary, int UploadedFiles, int NewlyDeleted);
}

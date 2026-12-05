namespace ZBack.Core;

public sealed class BackupRestoreService
{
    public async Task<RestoreResult> RestoreAsync(
        BackupSettings settings,
        RootManifest manifest,
        string? requestedPath,
        string targetRoot,
        bool includeDeletedEntries,
        bool reactivateRestoredEntries,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(targetRoot))
        {
            throw new InvalidOperationException("A restore target folder is required.");
        }

        var normalizedPath = NormalizePath(requestedPath);
        var target = Path.GetFullPath(targetRoot);
        var store = new AzureBlobStore(
            SettingsLoader.GetConnectionString(settings.Storage),
            SettingsLoader.GetContainerName(settings.Storage),
            SettingsLoader.GetAccessTier(settings.Storage));

        var selectedEntries = manifest.Entries
            .Where(pair => (pair.Value.Active || includeDeletedEntries || !string.IsNullOrEmpty(normalizedPath)) && IsIncluded(pair.Key, normalizedPath))
            .ToList();
        if (selectedEntries.Count == 0)
        {
            throw new InvalidOperationException("The selected backup path was not found.");
        }

        var reactivationCandidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in selectedEntries.Where(pair => pair.Value.Kind == "directory"))
        {
            Directory.CreateDirectory(BackupInventory.GetLocalPath(target, directory.Key));
            if (reactivateRestoredEntries)
            {
                reactivationCandidates.Add(directory.Key);
            }
        }

        var restored = 0;
        var skipped = 0;
        foreach (var pair in selectedEntries.Where(pair => pair.Value.Kind == "file"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destination = BackupInventory.GetLocalPath(target, pair.Key);
            var version = pair.Value.Versions.LastOrDefault() ?? throw new InvalidOperationException($"No backup version exists for '{pair.Key}'.");
            if (File.Exists(destination))
            {
                skipped++;
                if (reactivateRestoredEntries)
                {
                    var existingChecksum = await Hashing.Sha256Async(destination, cancellationToken);
                    if (string.Equals(existingChecksum, version.ChecksumSha256, StringComparison.Ordinal))
                    {
                        reactivationCandidates.Add(pair.Key);
                    }
                }

                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var temporaryPath = destination + ".zback-restore-" + Guid.NewGuid().ToString("N");
            try
            {
                await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, FileOptions.Asynchronous))
                {
                    await store.DownloadToAsync(version.BlobName, stream, cancellationToken);
                }

                var checksum = await Hashing.Sha256Async(temporaryPath, cancellationToken);
                if (!string.Equals(checksum, version.ChecksumSha256, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Checksum verification failed for '{pair.Key}'.");
                }

                File.Move(temporaryPath, destination, false);
                restored++;
                if (reactivateRestoredEntries)
                {
                    reactivationCandidates.Add(pair.Key);
                }
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }

        var reactivated = reactivateRestoredEntries
            ? await ReactivateEntriesAsync(store, manifest, reactivationCandidates, cancellationToken)
            : 0;
        return new RestoreResult(restored, skipped, reactivated);
    }

    private static async Task<int> ReactivateEntriesAsync(
        AzureBlobStore store,
        RootManifest manifest,
        IReadOnlySet<string> paths,
        CancellationToken cancellationToken)
    {
        var changed = 0;
        foreach (var path in paths)
        {
            if (!manifest.Entries.TryGetValue(path, out var entry) || (entry.Active && entry.DeletedUtc is null))
            {
                continue;
            }

            entry.Active = true;
            entry.DeletedUtc = null;
            changed++;
        }

        if (changed == 0)
        {
            return 0;
        }

        manifest.UpdatedUtc = DateTimeOffset.UtcNow;
        await store.PutJsonAsync($"manifests/roots/{manifest.RootId}.json", manifest, cancellationToken);

        var catalog = await store.GetJsonAsync<BackupCatalog>("manifests/catalog.json", cancellationToken);
        var summary = catalog?.Roots.FirstOrDefault(root => string.Equals(root.Id, manifest.RootId, StringComparison.OrdinalIgnoreCase));
        if (catalog is not null && summary is not null)
        {
            var activeFiles = manifest.Entries.Values.Where(entry => entry.Active && entry.Kind == "file").ToList();
            summary.ActiveFileCount = activeFiles.Count;
            summary.ActiveFileBytes = activeFiles.Sum(entry => entry.Size);
            summary.UpdatedUtc = manifest.UpdatedUtc;
            catalog.UpdatedUtc = manifest.UpdatedUtc;
            await store.PutJsonAsync("manifests/catalog.json", catalog, cancellationToken);
        }

        return changed;
    }

    private static bool IsIncluded(string entryPath, string requestedPath) =>
        string.IsNullOrEmpty(requestedPath) ||
        string.Equals(entryPath, requestedPath, StringComparison.OrdinalIgnoreCase) ||
        entryPath.StartsWith(requestedPath + "/", StringComparison.OrdinalIgnoreCase);

    private static string NormalizePath(string? path) => string.Join('/', (path ?? string.Empty)
        .Replace('\\', '/')
        .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(segment => segment != "." && segment != ".."));
}

public sealed record RestoreResult(int RestoredFiles, int SkippedExistingFiles, int ReactivatedEntries);

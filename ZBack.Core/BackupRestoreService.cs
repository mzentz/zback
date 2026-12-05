namespace ZBack.Core;

public sealed class BackupRestoreService
{
    public async Task<RestoreResult> RestoreAsync(
        BackupSettings settings,
        RootManifest manifest,
        string? requestedPath,
        string targetRoot,
        bool includeDeletedEntries,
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

        foreach (var directory in selectedEntries.Where(pair => pair.Value.Kind == "directory"))
        {
            Directory.CreateDirectory(BackupInventory.GetLocalPath(target, directory.Key));
        }

        var restored = 0;
        var skipped = 0;
        foreach (var pair in selectedEntries.Where(pair => pair.Value.Kind == "file"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destination = BackupInventory.GetLocalPath(target, pair.Key);
            if (File.Exists(destination))
            {
                skipped++;
                continue;
            }

            var version = pair.Value.Versions.LastOrDefault() ?? throw new InvalidOperationException($"No backup version exists for '{pair.Key}'.");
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
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }

        return new RestoreResult(restored, skipped);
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

public sealed record RestoreResult(int RestoredFiles, int SkippedExistingFiles);

namespace ZBack.Core;

public sealed class BackupInventory
{
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private BackupCatalog? _catalog;
    private Dictionary<string, RootManifest> _roots = new(StringComparer.OrdinalIgnoreCase);

    public async Task RefreshAsync(BackupSettings settings, CancellationToken cancellationToken)
    {
        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            var reader = new BackupManifestReader();
            _catalog = await reader.GetCatalogAsync(settings, cancellationToken);
            var roots = new Dictionary<string, RootManifest>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in _catalog.Roots)
            {
                var manifest = await reader.GetRootAsync(settings, root.Id, cancellationToken);
                if (manifest is not null)
                {
                    roots[root.Id] = manifest;
                }
            }

            _roots = roots;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task<BackupInventorySnapshot> GetSnapshotAsync(BackupSettings settings, CancellationToken cancellationToken)
    {
        if (_catalog is null)
        {
            await RefreshAsync(settings, cancellationToken);
        }

        return BuildSnapshot(settings);
    }

    private BackupInventorySnapshot BuildSnapshot(BackupSettings settings)
    {
        var catalog = _catalog ?? new BackupCatalog();
        var roots = new Dictionary<string, RootManifest>(_roots, StringComparer.OrdinalIgnoreCase);
        var configuredSources = settings.Sources.ToDictionary(
            source => Hashing.StableId(Path.GetFullPath(source.Path)),
            source => source,
            StringComparer.OrdinalIgnoreCase);
        var statuses = new Dictionary<string, RootInventoryStatus>(StringComparer.OrdinalIgnoreCase);

        var visibleRoots = catalog.Roots.Where(root => configuredSources.ContainsKey(root.Id)).ToList();
        foreach (var root in visibleRoots)
        {
            if (!roots.TryGetValue(root.Id, out var manifest))
            {
                statuses[root.Id] = new RootInventoryStatus(true, new HashSet<string>(StringComparer.OrdinalIgnoreCase), configuredSources[root.Id].Paused);
                continue;
            }

            var sourcePath = configuredSources.TryGetValue(root.Id, out var configuredSource) ? Path.GetFullPath(configuredSource.Path) : manifest.SourcePath;
            if (!Directory.Exists(sourcePath))
            {
                statuses[root.Id] = new RootInventoryStatus(true, new HashSet<string>(StringComparer.OrdinalIgnoreCase), configuredSource?.Paused ?? false);
                continue;
            }

            var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in manifest.Entries.Where(pair => pair.Value.Active))
            {
                var localPath = GetLocalPath(sourcePath, entry.Key);
                var exists = entry.Value.Kind == "directory" ? Directory.Exists(localPath) : File.Exists(localPath);
                if (!exists)
                {
                    missing.Add(entry.Key);
                }
            }

            statuses[root.Id] = new RootInventoryStatus(false, missing, configuredSource?.Paused ?? false);
        }

        var visibleCatalog = new BackupCatalog
        {
            MachineName = catalog.MachineName,
            ContainerName = catalog.ContainerName,
            UpdatedUtc = catalog.UpdatedUtc,
        };
        visibleCatalog.MachineNameHistory.AddRange(catalog.MachineNameHistory);
        visibleCatalog.Roots.AddRange(visibleRoots);
        return new BackupInventorySnapshot(visibleCatalog, roots, statuses);
    }

    internal static string GetLocalPath(string rootPath, string relativePath)
    {
        var fullRoot = Path.GetFullPath(rootPath);
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!fullPath.StartsWith(fullRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, comparison))
        {
            throw new InvalidOperationException("Manifest entry resolves outside its backup root.");
        }

        return fullPath;
    }
}

public sealed record BackupInventorySnapshot(
    BackupCatalog Catalog,
    IReadOnlyDictionary<string, RootManifest> Roots,
    IReadOnlyDictionary<string, RootInventoryStatus> Statuses);

public sealed record RootInventoryStatus(bool SourceRootMissing, IReadOnlySet<string> MissingPaths, bool Paused)
{
    public bool IsMissing(string path) => SourceRootMissing || MissingPaths.Contains(path);
    public int MissingCount(RootManifest manifest) => SourceRootMissing
        ? manifest.Entries.Count(entry => entry.Value.Active && entry.Value.Kind == "file")
        : MissingPaths.Count;
}

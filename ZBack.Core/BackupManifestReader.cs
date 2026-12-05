namespace ZBack.Core;

public sealed class BackupManifestReader
{
    public async Task<BackupCatalog> GetCatalogAsync(BackupSettings settings, CancellationToken cancellationToken)
    {
        var store = CreateStore(settings);
        return await store.GetJsonAsync<BackupCatalog>("manifests/catalog.json", cancellationToken) ?? new BackupCatalog();
    }

    public async Task<RootManifest?> GetRootAsync(BackupSettings settings, string rootId, CancellationToken cancellationToken)
    {
        var store = CreateStore(settings);
        return await store.GetJsonAsync<RootManifest>($"manifests/roots/{rootId}.json", cancellationToken);
    }

    public async Task<BackupHistory> GetHistoryAsync(BackupSettings settings, CancellationToken cancellationToken)
    {
        var store = CreateStore(settings);
        return await store.GetJsonAsync<BackupHistory>("manifests/history.json", cancellationToken) ?? new BackupHistory();
    }

    public async Task<IReadOnlyList<RootManifest>> GetAllRootsAsync(BackupSettings settings, CancellationToken cancellationToken)
    {
        var store = CreateStore(settings);
        var manifests = new List<RootManifest>();
        foreach (var blobName in await store.ListBlobNamesAsync("manifests/roots/", cancellationToken))
        {
            var manifest = await store.GetJsonAsync<RootManifest>(blobName, cancellationToken);
            if (manifest is not null)
            {
                manifests.Add(manifest);
            }
        }

        return manifests.OrderBy(manifest => manifest.SourcePath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static AzureBlobStore CreateStore(BackupSettings settings) => new(
        SettingsLoader.GetConnectionString(settings.Storage),
        SettingsLoader.GetContainerName(settings.Storage),
        SettingsLoader.GetAccessTier(settings.Storage));
}

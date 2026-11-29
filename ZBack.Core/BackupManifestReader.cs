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

    private static AzureBlobStore CreateStore(BackupSettings settings) => new(
        SettingsLoader.GetConnectionString(settings.Storage),
        settings.Storage.Container,
        SettingsLoader.GetAccessTier(settings.Storage));
}

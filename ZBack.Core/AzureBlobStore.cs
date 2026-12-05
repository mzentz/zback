using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace ZBack.Core;

public sealed class AzureBlobStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly BlobContainerClient _container;
    private readonly AccessTier _accessTier;

    public AzureBlobStore(string connectionString, string containerName, AccessTier accessTier)
    {
        _container = new BlobContainerClient(connectionString, containerName);
        _accessTier = accessTier;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken) => await _container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);

    public async Task<T?> GetJsonAsync<T>(string blobName, CancellationToken cancellationToken) where T : class
    {
        try
        {
            var response = await _container.GetBlobClient(blobName).DownloadContentAsync(cancellationToken);
            return JsonSerializer.Deserialize<T>(response.Value.Content.ToStream(), JsonOptions);
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    }

    public async Task PutJsonAsync<T>(string blobName, T value, CancellationToken cancellationToken)
    {
        var content = BinaryData.FromString(JsonSerializer.Serialize(value, JsonOptions));
        var options = new BlobUploadOptions { AccessTier = _accessTier };
        await _container.GetBlobClient(blobName).UploadAsync(content, options, cancellationToken);
    }

    public async Task UploadFileIfMissingAsync(string blobName, string filePath, CancellationToken cancellationToken)
    {
        var client = _container.GetBlobClient(blobName);
        if (await client.ExistsAsync(cancellationToken))
        {
            return;
        }

        var options = new BlobUploadOptions { AccessTier = _accessTier };
        await client.UploadAsync(filePath, options, cancellationToken);
    }

    public async Task<bool> DeleteIfExistsAsync(string blobName, CancellationToken cancellationToken) => await _container.GetBlobClient(blobName).DeleteIfExistsAsync(cancellationToken: cancellationToken);

    public async Task DownloadToAsync(string blobName, Stream destination, CancellationToken cancellationToken) =>
        await _container.GetBlobClient(blobName).DownloadToAsync(destination, cancellationToken);

    public async Task<IReadOnlyList<string>> ListBlobNamesAsync(string prefix, CancellationToken cancellationToken)
    {
        var names = new List<string>();
        await foreach (var blob in _container.GetBlobsAsync(prefix: prefix, cancellationToken: cancellationToken))
        {
            names.Add(blob.Name);
        }

        return names;
    }
}

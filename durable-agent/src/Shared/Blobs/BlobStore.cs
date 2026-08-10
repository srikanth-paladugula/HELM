using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using DurableAgent.Shared.Options;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Blobs;

/// <summary>
/// <see cref="IBlobStore"/> backed by Azure Blob Storage via Managed Identity (spec §14.6). Read SAS
/// URIs are minted with a user-delegation key so no account key is ever needed.
/// </summary>
public sealed class BlobStore : IBlobStore
{
    private readonly BlobServiceClient _service;

    /// <summary>Initializes the artifact store.</summary>
    /// <param name="blobOptions">Blob options carrying the account endpoint.</param>
    /// <param name="credential">The shared Azure credential.</param>
    public BlobStore(IOptions<BlobOptions> blobOptions, TokenCredential credential)
    {
        ArgumentNullException.ThrowIfNull(blobOptions);
        _service = BlobServiceClientFactory.Create(blobOptions.Value, credential);
    }

    /// <inheritdoc />
    public async Task<string> PutAsync(string container, string path, Stream content, string contentType, CancellationToken ct)
    {
        var blob = _service.GetBlobContainerClient(container).GetBlobClient(path);
        await blob.UploadAsync(
            content,
            new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = contentType } },
            ct).ConfigureAwait(false);
        return blob.Uri.ToString();
    }

    /// <inheritdoc />
    public async Task<Stream> GetAsync(string container, string path, CancellationToken ct)
    {
        var blob = _service.GetBlobContainerClient(container).GetBlobClient(path);
        return await blob.OpenReadAsync(cancellationToken: ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Uri> GetReadSasAsync(string container, string path, TimeSpan ttl, CancellationToken ct)
    {
        var blob = _service.GetBlobContainerClient(container).GetBlobClient(path);
        var startsOn = DateTimeOffset.UtcNow.AddMinutes(-5);
        var expiresOn = DateTimeOffset.UtcNow.Add(ttl);

        UserDelegationKey key = await _service
            .GetUserDelegationKeyAsync(startsOn, expiresOn, ct)
            .ConfigureAwait(false);

        var sas = new BlobSasBuilder(BlobSasPermissions.Read, expiresOn)
        {
            BlobContainerName = container,
            BlobName = path,
            Resource = "b",
            StartsOn = startsOn,
        };

        var query = sas.ToSasQueryParameters(key, _service.AccountName).ToString();
        return new UriBuilder(blob.Uri) { Query = query }.Uri;
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string container, string path, CancellationToken ct)
    {
        var blob = _service.GetBlobContainerClient(container).GetBlobClient(path);
        await blob.DeleteIfExistsAsync(cancellationToken: ct).ConfigureAwait(false);
    }
}

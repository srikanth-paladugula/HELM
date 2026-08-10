using System.Security.Cryptography;
using System.Text;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using DurableAgent.Contracts;
using DurableAgent.Shared.Options;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Payloads;

/// <summary>
/// <see cref="IPayloadStore"/> backed by Azure Blob Storage via Managed Identity (spec §14.3). Blobs
/// are named by content sha256 for integrity and dedupe; content at or under
/// <c>Payload:InlineMaxBytes</c> stays inline.
/// </summary>
public sealed class PayloadStore : IPayloadStore
{
    private readonly BlobContainerClient _container;
    private readonly int _inlineMaxBytes;

    /// <summary>Initializes the payload store.</summary>
    /// <param name="blobOptions">Blob options carrying the endpoint and payload container.</param>
    /// <param name="payloadOptions">Payload options carrying the inline size limit.</param>
    /// <param name="credential">The shared Azure credential.</param>
    public PayloadStore(
        IOptions<BlobOptions> blobOptions,
        IOptions<PayloadOptions> payloadOptions,
        TokenCredential credential)
    {
        ArgumentNullException.ThrowIfNull(blobOptions);
        ArgumentNullException.ThrowIfNull(payloadOptions);
        var service = Blobs.BlobServiceClientFactory.Create(blobOptions.Value, credential);
        _container = service.GetBlobContainerClient(blobOptions.Value.Container);
        _inlineMaxBytes = payloadOptions.Value.InlineMaxBytes;
    }

    /// <inheritdoc />
    public async Task<PayloadRef> PackAsync(string content, string contentType, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var bytes = Encoding.UTF8.GetBytes(content);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));

        if (bytes.Length <= _inlineMaxBytes)
        {
            return new PayloadRef
            {
                Kind = PayloadKind.Inline,
                Inline = content,
                ContentType = contentType,
                SizeBytes = bytes.Length,
                Sha256 = sha256,
            };
        }

        var blob = _container.GetBlobClient(sha256);
        if (!await blob.ExistsAsync(ct).ConfigureAwait(false))
        {
            using var stream = new MemoryStream(bytes, writable: false);
            await blob.UploadAsync(
                stream,
                new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = contentType } },
                ct).ConfigureAwait(false);
        }

        return new PayloadRef
        {
            Kind = PayloadKind.Blob,
            BlobUri = blob.Uri.ToString(),
            ContentType = contentType,
            SizeBytes = bytes.Length,
            Sha256 = sha256,
        };
    }

    /// <inheritdoc />
    public async Task<string> UnpackAsync(PayloadRef pref, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pref);
        if (pref.Kind == PayloadKind.Inline)
        {
            return pref.Inline ?? "";
        }

        if (string.IsNullOrEmpty(pref.BlobUri))
        {
            throw new InvalidOperationException("Blob-kind PayloadRef has no BlobUri.");
        }

        var blob = _container.GetBlobClient(new Uri(pref.BlobUri).Segments[^1]);
        BlobDownloadResult result = await blob.DownloadContentAsync(ct).ConfigureAwait(false);
        return result.Content.ToString();
    }
}

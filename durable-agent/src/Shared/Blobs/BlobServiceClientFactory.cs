using Azure.Core;
using Azure.Storage.Blobs;
using DurableAgent.Shared.Options;

namespace DurableAgent.Shared.Blobs;

/// <summary>
/// Builds a <see cref="BlobServiceClient"/>, preferring shared-key auth via a connection string for a
/// local dev / emulator endpoint (Azurite). The Azure SDK rejects a <see cref="TokenCredential"/> over
/// the emulator's plain-HTTP endpoint (<c>Cannot use TokenCredential without HTTPS</c>), so
/// <see cref="BlobOptions.ConnectionString"/> is preferred when set. Production uses Managed Identity
/// against the HTTPS account endpoint (spec §14.3/§14.6).
/// </summary>
internal static class BlobServiceClientFactory
{
    public static BlobServiceClient Create(BlobOptions options, TokenCredential credential)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            return new BlobServiceClient(options.ConnectionString);
        }

        return new BlobServiceClient(new Uri(options.Endpoint), credential);
    }
}

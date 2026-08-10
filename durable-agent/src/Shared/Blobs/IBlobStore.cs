namespace DurableAgent.Shared.Blobs;

/// <summary>
/// Path-addressed business-artifact I/O (spec §14.6), distinct from the sha256-addressed
/// <c>IPayloadStore</c> (§14.3). Stores input documents a turn reads and deliverables a turn produces,
/// with human-meaningful paths and a lifecycle independent of payloads/audit.
/// </summary>
public interface IBlobStore
{
    /// <summary>Uploads an artifact and returns its blob URI.</summary>
    /// <param name="container">The container name.</param>
    /// <param name="path">The human-meaningful blob path.</param>
    /// <param name="content">The content stream.</param>
    /// <param name="contentType">The MIME content type.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The uploaded blob URI.</returns>
    public Task<string> PutAsync(string container, string path, Stream content, string contentType, CancellationToken ct);

    /// <summary>Downloads an artifact as a stream.</summary>
    /// <param name="container">The container name.</param>
    /// <param name="path">The blob path.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The content stream.</returns>
    public Task<Stream> GetAsync(string container, string path, CancellationToken ct);

    /// <summary>Creates a scoped, time-limited read SAS URI for user download.</summary>
    /// <param name="container">The container name.</param>
    /// <param name="path">The blob path.</param>
    /// <param name="ttl">How long the SAS remains valid.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A read-only SAS URI.</returns>
    public Task<Uri> GetReadSasAsync(string container, string path, TimeSpan ttl, CancellationToken ct);

    /// <summary>Deletes an artifact (participates in the GDPR deletion flow).</summary>
    /// <param name="container">The container name.</param>
    /// <param name="path">The blob path.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the blob is deleted.</returns>
    public Task DeleteAsync(string container, string path, CancellationToken ct);
}

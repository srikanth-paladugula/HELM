using DurableAgent.Contracts;

namespace DurableAgent.Shared.Payloads;

/// <summary>
/// Packs/unpacks content across a Durable Task boundary as a <see cref="PayloadRef"/> (spec §14.3).
/// Content at or under the inline limit travels inline; larger content spills to a private,
/// sha256-addressed blob. This is the uniform envelope that neutralizes the DTS payload ceiling (C4).
/// </summary>
public interface IPayloadStore
{
    /// <summary>Packs content into a <see cref="PayloadRef"/> (inline when small, else blob-backed).</summary>
    /// <param name="content">The content to pack.</param>
    /// <param name="contentType">The MIME content type.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A payload reference to the content.</returns>
    public Task<PayloadRef> PackAsync(string content, string contentType, CancellationToken ct);

    /// <summary>Unpacks a <see cref="PayloadRef"/> back to its string content.</summary>
    /// <param name="pref">The payload reference.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The content.</returns>
    public Task<string> UnpackAsync(PayloadRef pref, CancellationToken ct);
}

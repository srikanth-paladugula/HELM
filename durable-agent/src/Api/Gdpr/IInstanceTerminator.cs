using Microsoft.DurableTask.Client;

namespace DurableAgent.Api.Gdpr;

/// <summary>
/// Terminates a durable orchestration instance. Wraps <see cref="DurableTaskClient"/> so the
/// GDPR purge service can be tested without faking the abstract client (spec Appendix C / 13c).
/// </summary>
public interface IInstanceTerminator
{
    /// <summary>Terminates the instance if it is live; a no-op when missing or already terminal.</summary>
    /// <param name="instanceId">The orchestration instance id (= conversation id).</param>
    /// <param name="ct">Cancellation token.</param>
    public Task TerminateAsync(string instanceId, CancellationToken ct);
}

/// <summary>Default <see cref="IInstanceTerminator"/> backed by <see cref="DurableTaskClient"/>.</summary>
public sealed class DurableInstanceTerminator(DurableTaskClient client) : IInstanceTerminator
{
    private readonly DurableTaskClient _client = client;

    /// <inheritdoc />
    public async Task TerminateAsync(string instanceId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        try
        {
            await _client.TerminateInstanceAsync(instanceId, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // Instance missing or already terminal — purge is idempotent.
        }
    }
}

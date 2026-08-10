using System.Runtime.CompilerServices;
using DurableAgent.Shared.Tokens;
using DurableAgent.Worker.Activities;

namespace DurableAgent.Worker.Hosting;

/// <summary>
/// A token broker for the local ACP adapter path. The GitHub Copilot CLI authenticates ambiently on
/// the developer machine, so no per-user GitHub token is fetched from Key Vault; a placeholder is
/// returned to satisfy the turn contract. The real broker (Key Vault + lease + refresh, spec §7.3)
/// remains the production implementation.
/// </summary>
public sealed class LocalAmbientTokenBroker : ITokenBroker
{
    /// <inheritdoc />
    public Task<string> GetUsableTokenAsync(string oid, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oid);
        return Task.FromResult("ambient"); // Ignored by the ACP adapter; the CLI uses ambient auth.
    }
}

/// <summary>
/// A no-op <see cref="IControlChannelSubscriber"/> for the local adapter (spec §F5). Steering/cancel
/// over Web PubSub requires the Web PubSub client SDK, which is not part of the local build; the
/// subscription yields nothing and completes when the turn ends.
/// </summary>
public sealed class NoOpControlChannelSubscriber : IControlChannelSubscriber
{
    /// <inheritdoc />
    public async IAsyncEnumerable<ControlMessage> SubscribeAsync(
        string conversationId, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }
}

/// <summary>
/// A permissive <see cref="IToolSchemaValidator"/> for the local adapter. Real per-tool schema
/// validation (spec §F2) is provided by the MCP tool schema registry in a full deployment.
/// </summary>
public sealed class AllowAllToolSchemaValidator : IToolSchemaValidator
{
    /// <inheritdoc />
    public string? Validate(string toolName, object args) => null;
}

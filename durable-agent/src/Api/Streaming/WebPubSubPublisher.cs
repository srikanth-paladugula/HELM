using Azure.Core;
using Azure.Messaging.WebPubSub;
using DurableAgent.Contracts;
using DurableAgent.Shared.Options;
using Microsoft.Extensions.Options;

namespace DurableAgent.Api.Streaming;

/// <summary>A scoped Web PubSub client access grant (spec §13.2).</summary>
/// <param name="Url">The client access URL (includes the access token).</param>
public sealed record WebPubSubClientAccess(string Url);

/// <summary>
/// Publishes to Web PubSub groups and mints scoped client access URLs (spec §13.2). The token stream
/// is a non-durable plane distinct from DTS <c>customStatus</c> milestones (C6).
/// </summary>
public interface IWebPubSubPublisher
{
    /// <summary>Publishes a JSON message to a conversation's group.</summary>
    /// <param name="group">The group name (e.g. <c>conv:{id}</c> or <c>ctrl:{id}</c>).</param>
    /// <param name="json">The JSON payload.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when published.</returns>
    public Task PublishToGroupAsync(string group, string json, CancellationToken ct);

    /// <summary>Mints a client access URL scoped to a conversation's group (spec §6.4).</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The scoped client access.</returns>
    public Task<WebPubSubClientAccess> NegotiateAsync(string conversationId, CancellationToken ct);
}

/// <summary>
/// <see cref="IWebPubSubPublisher"/> backed by <see cref="WebPubSubServiceClient"/> via Managed
/// Identity (spec §13.2). Client access is scoped to the conversation's group only.
/// </summary>
public sealed class WebPubSubPublisher : IWebPubSubPublisher
{
    private readonly WebPubSubServiceClient _client;

    /// <summary>Initializes the publisher.</summary>
    /// <param name="config">Web PubSub configuration (endpoint, hub).</param>
    /// <param name="credential">The shared Azure credential.</param>
    public WebPubSubPublisher(Microsoft.Extensions.Configuration.IConfiguration config, TokenCredential credential)
    {
        ArgumentNullException.ThrowIfNull(config);
        var endpoint = config[ConfigKeys.WebPubSubEndpoint] ?? throw new InvalidOperationException("WebPubSub endpoint not configured.");
        var hub = config[ConfigKeys.WebPubSubHub] ?? "agentstream";
        _client = new WebPubSubServiceClient(new Uri(endpoint), hub, credential);
    }

    /// <inheritdoc />
    public async Task PublishToGroupAsync(string group, string json, CancellationToken ct) =>
        await _client.SendToGroupAsync(group, json).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<WebPubSubClientAccess> NegotiateAsync(string conversationId, CancellationToken ct)
    {
        var group = $"conv:{conversationId}";
        var uri = _client.GetClientAccessUri(
            expiresAfter: TimeSpan.FromHours(1),
            userId: null,
            roles: [$"webpubsub.joinLeaveGroup.{group}", $"webpubsub.sendToGroup.{group}"],
            groups: [group],
            cancellationToken: ct);
        return Task.FromResult(new WebPubSubClientAccess(uri.ToString()));
    }
}

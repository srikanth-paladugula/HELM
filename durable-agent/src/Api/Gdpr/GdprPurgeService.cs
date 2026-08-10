using DurableAgent.Contracts;
using DurableAgent.Shared.Cosmos;
using Microsoft.Extensions.Logging;

namespace DurableAgent.Api.Gdpr;

/// <summary>
/// GDPR hard-purge escalation (spec Appendix C / 13c). Beyond the soft-delete performed on
/// <c>DELETE /conversations/{id}</c> (terminate + remove transcript + conversation doc), this
/// escalates to a durable, idempotent hard purge: it terminates the instance, deletes the
/// transcript and conversation record, and submits a telemetry purge. Each step tolerates
/// "already gone" so the operation can be safely retried.
/// </summary>
public sealed partial class GdprPurgeService(
    IInstanceTerminator terminator,
    ITranscriptStore transcript,
    IConversationStore conversations,
    IProgressStore progress,
    IAppInsightsPurger telemetryPurger,
    ILogger<GdprPurgeService> logger)
{
    private readonly IInstanceTerminator _terminator = terminator;
    private readonly ITranscriptStore _transcript = transcript;
    private readonly IConversationStore _conversations = conversations;
    private readonly IProgressStore _progress = progress;
    private readonly IAppInsightsPurger _telemetryPurger = telemetryPurger;
    private readonly ILogger<GdprPurgeService> _logger = logger;

    /// <summary>Performs the idempotent hard purge for a conversation owned by <paramref name="ownerOid"/>.</summary>
    /// <param name="ownerOid">The subject (owner) object id.</param>
    /// <param name="conversationId">The conversation id to purge.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The telemetry purge operation id.</returns>
    public async Task<string> PurgeAsync(string ownerOid, string conversationId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerOid);
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);

        await _terminator.TerminateAsync(conversationId, ct).ConfigureAwait(false);
        await _transcript.DeleteConversationAsync(conversationId, ct).ConfigureAwait(false);
        await _progress.DeleteConversationAsync(conversationId, ct).ConfigureAwait(false);
        await _conversations.DeleteAsync(ownerOid, conversationId, ct).ConfigureAwait(false);
        var purgeId = await _telemetryPurger.SubmitPurgeAsync(conversationId, ct).ConfigureAwait(false);

        LogPurgeCompleted(_logger, conversationId, ownerOid, purgeId);
        return purgeId;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "GDPR hard-purge completed for conversation {ConversationId} (owner {OwnerOid}, telemetry purgeId {PurgeId}).")]
    private static partial void LogPurgeCompleted(ILogger logger, string conversationId, string ownerOid, string purgeId);
}

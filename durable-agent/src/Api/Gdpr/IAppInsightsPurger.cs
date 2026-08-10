using Microsoft.Extensions.Logging;

namespace DurableAgent.Api.Gdpr;

/// <summary>
/// Submits a hard-purge of a subject's telemetry from Application Insights / Log Analytics
/// (spec Appendix C / 13c). The concrete implementation issues the Log Analytics
/// <c>purge</c> operation; the default logs the intent so the pipeline is wired end-to-end
/// without requiring the workspace data-plane in tests.
/// </summary>
public interface IAppInsightsPurger
{
    /// <summary>Submits a purge for all telemetry associated with the conversation.</summary>
    /// <param name="conversationId">The conversation id used as the telemetry correlation key.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An opaque purge operation id (for status polling).</returns>
    public Task<string> SubmitPurgeAsync(string conversationId, CancellationToken ct);
}

/// <summary>Default <see cref="IAppInsightsPurger"/> that records the purge intent.</summary>
public sealed partial class LoggingAppInsightsPurger(ILogger<LoggingAppInsightsPurger> logger) : IAppInsightsPurger
{
    private readonly ILogger<LoggingAppInsightsPurger> _logger = logger;

    /// <inheritdoc />
    public Task<string> SubmitPurgeAsync(string conversationId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        var purgeId = Guid.NewGuid().ToString("N");
        LogPurgeSubmitted(_logger, conversationId, purgeId);
        return Task.FromResult(purgeId);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "GDPR telemetry purge submitted for conversation {ConversationId} (purgeId {PurgeId}).")]
    private static partial void LogPurgeSubmitted(ILogger logger, string conversationId, string purgeId);
}

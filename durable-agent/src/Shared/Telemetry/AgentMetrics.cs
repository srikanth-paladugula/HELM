using System.Diagnostics;
using System.Diagnostics.Metrics;
using DurableAgent.Contracts;

namespace DurableAgent.Shared.Telemetry;

/// <summary>
/// The agent's OpenTelemetry metrics (spec §15.3/§15.6). Emits the instruments the Grafana dashboard
/// expects — <c>copilot.prompt_tokens</c>, <c>copilot.completion_tokens</c>, and
/// <c>agent_compaction_events</c> — on the <see cref="AgentTelemetry.AgentSourceName"/> meter, stamped
/// with the correlation dimensions (§15.1).
/// </summary>
public sealed class AgentMetrics : IDisposable
{
    private readonly Meter _meter;
    private readonly Counter<long> _promptTokens;
    private readonly Counter<long> _completionTokens;
    private readonly Counter<long> _compactionEvents;

    /// <summary>Initializes the meter and instruments.</summary>
    public AgentMetrics()
    {
        _meter = new Meter(AgentTelemetry.AgentSourceName);
        _promptTokens = _meter.CreateCounter<long>("copilot.prompt_tokens", unit: "token", description: "Prompt tokens consumed per turn.");
        _completionTokens = _meter.CreateCounter<long>("copilot.completion_tokens", unit: "token", description: "Completion tokens produced per turn.");
        _compactionEvents = _meter.CreateCounter<long>("agent_compaction_events", unit: "event", description: "SDK compaction checkpoints observed.");
    }

    /// <summary>Records the metrics for one completed turn.</summary>
    /// <param name="telemetry">The per-turn telemetry.</param>
    public void RecordTurn(TurnTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        var tags = new TagList
        {
            { "conversationId", telemetry.ConversationId },
            { "oid", telemetry.Oid },
        };

        _promptTokens.Add(telemetry.PromptTokens, tags);
        _completionTokens.Add(telemetry.CompletionTokens, tags);
        if (telemetry.Compaction is not null)
        {
            _compactionEvents.Add(1, tags);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _meter.Dispose();
}

using DurableAgent.Contracts;
using DurableAgent.Worker.Activities;
using DurableAgent.Worker.Copilot;
using DurableAgent.Shared.Tokens;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DurableAgent.Worker.Hosting;

/// <summary>
/// A configuration-backed <see cref="IProfileProvider"/> (spec §11.8). v1 serves a single <c>base</c>
/// profile; richer profile loading from <c>Agent:ProfilesPath</c> is deployment configuration.
/// </summary>
public sealed class ConfigProfileProvider : IProfileProvider
{
    private readonly AgentProfile _baseProfile;

    /// <summary>Initializes the provider from configuration.</summary>
    /// <param name="config">The application configuration.</param>
    public ConfigProfileProvider(IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var model = config[ConfigKeys.CliModel] ?? "gpt-4.1";
        _baseProfile = new AgentProfile(
            Key: "base",
            Description: "Default base agent.",
            SystemPrompt: "You are a helpful, safe assistant.",
            AllowedTools: null,
            Skills: [],
            McpServers: null,
            Infer: false,
            Model: model,
            FactExtraction: FactExtractionMode.Inline);
    }

    /// <inheritdoc />
    public AgentProfile GetProfile(string persona) => _baseProfile;

    /// <inheritdoc />
    public IReadOnlyList<AgentProfile> All => [_baseProfile];
}

/// <summary>Emits per-turn telemetry via <see cref="ILogger"/> + metrics (spec §10.6, §15). App Insights export flows through OTel.</summary>
public sealed class LoggerTelemetryEmitter : ITelemetryEmitter
{
    private readonly ILogger<LoggerTelemetryEmitter> _logger;
    private readonly DurableAgent.Shared.Telemetry.AgentMetrics _metrics;

    /// <summary>Initializes the emitter.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="metrics">The agent metrics.</param>
    public LoggerTelemetryEmitter(ILogger<LoggerTelemetryEmitter> logger, DurableAgent.Shared.Telemetry.AgentMetrics metrics)
    {
        _logger = logger;
        _metrics = metrics;
    }

    /// <inheritdoc />
    public Task EmitAsync(TurnTelemetry telemetry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        _metrics.RecordTurn(telemetry);
        _logger.LogInformation(
            "Turn telemetry conversation={ConversationId} turn={TurnId} session={SessionId} promptTokens={PromptTokens} completionTokens={CompletionTokens} tools={ToolCount}",
            telemetry.ConversationId, telemetry.TurnId, telemetry.SessionId,
            telemetry.PromptTokens, telemetry.CompletionTokens, telemetry.Tools.Count);
        return Task.CompletedTask;
    }
}

/// <summary>
/// A logging no-op <see cref="IStreamPublisher"/> for the worker (spec §13.2). The live Web PubSub
/// publisher is wired in the streaming layer (Phase 8/13.2).
/// </summary>
public sealed class NoOpStreamPublisher : IStreamPublisher
{
    private readonly ILogger<NoOpStreamPublisher> _logger;

    /// <summary>Initializes the publisher.</summary>
    /// <param name="logger">The logger.</param>
    public NoOpStreamPublisher(ILogger<NoOpStreamPublisher> logger) => _logger = logger;

    /// <inheritdoc />
    public Task PublishDeltaAsync(string conversationId, string delta, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task PublishIdleAsync(string conversationId, CancellationToken ct)
    {
        _logger.LogDebug("session.idle for conversation {ConversationId}", conversationId);
        return Task.CompletedTask;
    }
}

/// <summary>
/// A Cosmos-backed <see cref="IProgressPublisher"/> (spec §13.2). Persists best-effort intra-turn
/// progress to the <c>progress</c> store with a monotonic <see cref="ProgressEvent.Seq"/> (seeded
/// from ticks so ordering survives restarts). Every write is wrapped so a store failure can never
/// break the turn — progress is a non-durable UX signal, not part of the durable plan.
/// </summary>
public sealed class CosmosProgressPublisher : IProgressPublisher
{
    private readonly DurableAgent.Shared.Cosmos.IProgressStore _store;
    private readonly TimeProvider _time;
    private readonly ILogger<CosmosProgressPublisher> _logger;
    private long _seq;

    /// <summary>Initializes the publisher.</summary>
    /// <param name="store">The progress store.</param>
    /// <param name="time">The time provider.</param>
    /// <param name="logger">The logger.</param>
    public CosmosProgressPublisher(
        DurableAgent.Shared.Cosmos.IProgressStore store,
        TimeProvider time,
        ILogger<CosmosProgressPublisher> logger)
    {
        _store = store;
        _time = time;
        _logger = logger;
        _seq = time.GetUtcNow().UtcTicks;
    }

    /// <inheritdoc />
    public Task ReasoningAsync(string conversationId, string turnId, string text, CancellationToken ct) =>
        WriteAsync(conversationId, turnId, ProgressKinds.Reasoning, text, toolName: null, phase: null, mutating: false, ct);

    /// <inheritdoc />
    public Task ToolAsync(string conversationId, string turnId, string toolName, string phase, bool mutating, CancellationToken ct) =>
        WriteAsync(conversationId, turnId, ProgressKinds.Tool, text: null, toolName, phase, mutating, ct);

    /// <inheritdoc />
    public Task PlanAsync(string conversationId, string turnId, string text, CancellationToken ct) =>
        WriteAsync(conversationId, turnId, ProgressKinds.Plan, text, toolName: null, phase: null, mutating: false, ct);

    /// <inheritdoc />
    public Task MilestoneAsync(string conversationId, string turnId, string label, CancellationToken ct) =>
        WriteAsync(conversationId, turnId, ProgressKinds.Milestone, label, toolName: null, phase: null, mutating: false, ct);

    private async Task WriteAsync(
        string conversationId, string turnId, string kind, string? text,
        string? toolName, string? phase, bool mutating, CancellationToken ct)
    {
        var seq = Interlocked.Increment(ref _seq);
        var evt = new ProgressEvent
        {
            Id = $"{turnId}-{seq}",
            ConversationId = conversationId,
            TurnId = turnId,
            Seq = seq,
            Kind = kind,
            Text = text,
            ToolName = toolName,
            Phase = phase,
            Mutating = mutating,
            At = _time.GetUtcNow(),
        };

        try
        {
            await _store.AppendAsync(evt, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Best-effort: never let a progress write break the turn (§13.2).
            _logger.LogDebug(ex, "Progress append failed for conversation {ConversationId} ({Kind}).", conversationId, kind);
        }
    }
}

/// <summary>A no-op <see cref="IProgressPublisher"/> for paths where progress relay is disabled.</summary>
public sealed class NoOpProgressPublisher : IProgressPublisher
{
    /// <inheritdoc />
    public Task ReasoningAsync(string conversationId, string turnId, string text, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task ToolAsync(string conversationId, string turnId, string toolName, string phase, bool mutating, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task PlanAsync(string conversationId, string turnId, string text, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task MilestoneAsync(string conversationId, string turnId, string label, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Placeholder seams whose live implementations are provided by later phases or at deployment:
/// the Copilot SDK adapter (§11), the durable idempotency gate (via the Durable Task client), the
/// out-of-session tool invoker (§10.7), GitHub token refresh + lease (Linking §7), and approver
/// notification (§10.2). They complete the worker DI graph and throw a clear error if invoked before
/// being wired.
/// </summary>
public static class PendingSeams
{
    private static InvalidOperationException NotWired(string what) =>
        new($"'{what}' is a deployment/cross-phase seam and is not wired in this build. See the referenced spec section.");

    /// <summary>Pending Copilot client factory (§11.2 — SDK adapter).</summary>
    public sealed class CopilotClientFactory : ICopilotClientFactory
    {
        /// <inheritdoc />
        public ICopilotClient GetClient(string conversationId) => throw NotWired("ICopilotClientFactory (Copilot SDK adapter, §11.2)");
    }

    /// <summary>Pending idempotency gate (§9.3 — Durable Task client entity access).</summary>
    public sealed class IdempotencyGate : IIdempotencyGate
    {
        /// <inheritdoc />
        public Task<Entities.IdempotencyResult> TryBeginAsync(string idempotencyKey, CancellationToken ct) =>
            throw NotWired("IIdempotencyGate (IdempotencyEntity via Durable Task client, §9.3)");

        /// <inheritdoc />
        public Task CompleteAsync(string idempotencyKey, PayloadRef result, CancellationToken ct) =>
            throw NotWired("IIdempotencyGate (IdempotencyEntity via Durable Task client, §9.3)");
    }

    /// <summary>Pending out-of-session tool invoker (§10.7).</summary>
    public sealed class ToolInvoker : IToolInvoker
    {
        /// <inheritdoc />
        public Task<PayloadRef> InvokeAsync(string toolName, object args, string idempotencyKey, CancellationToken ct) =>
            throw NotWired("IToolInvoker (MCP/HTTP tool backend, §10.7)");
    }

    /// <summary>Pending token lease gate (TokenLeaseEntity §9.2).</summary>
    public sealed class TokenLeaseGate : ITokenLeaseGate
    {
        /// <inheritdoc />
        public Task<bool> TryAcquireAsync(string oid, CancellationToken ct) =>
            throw NotWired("ITokenLeaseGate (TokenLeaseEntity §9.2)");

        /// <inheritdoc />
        public Task ReleaseAsync(string oid, CancellationToken ct) =>
            throw NotWired("ITokenLeaseGate (TokenLeaseEntity §9.2)");
    }

    /// <summary>Pending approver notification sender (§10.2).</summary>
    public sealed class ApprovalNotificationSender : IApprovalNotificationSender
    {
        /// <inheritdoc />
        public Task SendAsync(string conversationId, ApprovalRequest request, string approvalToken, CancellationToken ct) =>
            throw NotWired("IApprovalNotificationSender (§10.2)");
    }

    /// <summary>Pending per-tool argument schema validator (§F2 — MCP tool schema registry).</summary>
    public sealed class ToolSchemaValidator : IToolSchemaValidator
    {
        /// <inheritdoc />
        public string? Validate(string toolName, object args) =>
            throw NotWired("IToolSchemaValidator (MCP tool schema registry, §F2)");
    }

    /// <summary>Pending control-channel subscriber (§F5 — Web PubSub client for <c>ctrl:{id}</c> group).</summary>
    public sealed class ControlChannelSubscriber : IControlChannelSubscriber
    {
        /// <inheritdoc />
        public IAsyncEnumerable<ControlMessage> SubscribeAsync(string conversationId, CancellationToken ct) =>
            throw NotWired("IControlChannelSubscriber (Web PubSub ctrl-group, §F5/§11.12)");
    }
}

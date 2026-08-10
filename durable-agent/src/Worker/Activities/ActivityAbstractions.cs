using DurableAgent.Contracts;
using DurableAgent.Worker.Entities;

namespace DurableAgent.Worker.Activities;

/// <summary>
/// Gates mutating actions on a replay-stable idempotency key (spec §9.3, §10.1). The concrete
/// implementation talks to the <c>IdempotencyEntity</c> (wired with the Durable Task client in the
/// worker host); the interface keeps the activities unit-testable.
/// </summary>
public interface IIdempotencyGate
{
    /// <summary>Begins the keyed action, or reports the stored result if already done.</summary>
    /// <param name="idempotencyKey">The replay-stable key.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The idempotency result.</returns>
    Task<IdempotencyResult> TryBeginAsync(string idempotencyKey, CancellationToken ct);

    /// <summary>Marks the keyed action complete and stores its result.</summary>
    /// <param name="idempotencyKey">The replay-stable key.</param>
    /// <param name="result">The result payload to store.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when stored.</returns>
    Task CompleteAsync(string idempotencyKey, PayloadRef result, CancellationToken ct);
}

/// <summary>
/// Publishes streaming turn events to the Web PubSub group <c>conv:{id}</c> (spec §10.1 step 7,
/// §13.2). The concrete publisher lives in the API/streaming layer; this is the worker-side seam.
/// </summary>
public interface IStreamPublisher
{
    /// <summary>Publishes an assistant message delta token.</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="delta">The delta text.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when published.</returns>
    Task PublishDeltaAsync(string conversationId, string delta, CancellationToken ct);

    /// <summary>Publishes the session-idle (turn complete) event.</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when published.</returns>
    Task PublishIdleAsync(string conversationId, CancellationToken ct);
}

/// <summary>
/// Publishes best-effort, non-durable intra-turn progress (reasoning / plan / tool / milestone) to
/// the Cosmos <c>progress</c> store so the API can relay a live "background processing" feed and a
/// persisted activity log to the client (spec §13.2). Metadata only — never tool bodies or secrets
/// (§15.4, §16). All methods are fire-and-forget safe: failures must never break a turn.
/// </summary>
public interface IProgressPublisher
{
    /// <summary>Records a coalesced chunk of the model's streamed reasoning text.</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="turnId">The turn id (groups the activity log under a message).</param>
    /// <param name="text">The reasoning text chunk.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when recorded.</returns>
    Task ReasoningAsync(string conversationId, string turnId, string text, CancellationToken ct);

    /// <summary>Records a tool invocation lifecycle update (name + phase; never args/response bodies).</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="turnId">The turn id.</param>
    /// <param name="toolName">The tool name.</param>
    /// <param name="phase">Lifecycle phase: <c>started</c>, <c>finished</c>, or <c>failed</c>.</param>
    /// <param name="mutating">Whether the call is a mutating/high-impact tool (best-effort).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when recorded.</returns>
    Task ToolAsync(string conversationId, string turnId, string toolName, string phase, bool mutating, CancellationToken ct);

    /// <summary>Records a plan / step update emitted by the agent.</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="turnId">The turn id.</param>
    /// <param name="text">The plan text.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when recorded.</returns>
    Task PlanAsync(string conversationId, string turnId, string text, CancellationToken ct);

    /// <summary>Records a turn-level milestone (e.g. "Working on your request").</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="turnId">The turn id.</param>
    /// <param name="label">The milestone label.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when recorded.</returns>
    Task MilestoneAsync(string conversationId, string turnId, string label, CancellationToken ct);
}

/// <summary>Provides the loaded agent profiles / personas (spec §11.8).</summary>
public interface IProfileProvider
{
    /// <summary>Gets a profile by persona key, falling back to <c>base</c>.</summary>
    /// <param name="persona">The persona key.</param>
    /// <returns>The agent profile.</returns>
    AgentProfile GetProfile(string persona);

    /// <summary>All loaded profiles (passed as native custom agents).</summary>
    IReadOnlyList<AgentProfile> All { get; }
}

/// <summary>Emits per-turn telemetry to the observability store (spec §10.6, §15).</summary>
public interface ITelemetryEmitter
{
    /// <summary>Emits per-turn telemetry.</summary>
    /// <param name="telemetry">The turn telemetry.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when emitted.</returns>
    Task EmitAsync(TurnTelemetry telemetry, CancellationToken ct);
}

/// <summary>
/// Out-of-session tool execution for approved actions (spec §10.7). A thin, typed, resilient HTTP
/// call to the tool's backing MCP server/API, forwarding the idempotency key downstream. Never
/// exposed to the model.
/// </summary>
public interface IToolInvoker
{
    /// <summary>Invokes a tool out-of-session with an idempotency key.</summary>
    /// <param name="toolName">The tool name.</param>
    /// <param name="args">The tool arguments.</param>
    /// <param name="idempotencyKey">The replay-stable idempotency key (forwarded downstream).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The tool result payload.</returns>
    Task<PayloadRef> InvokeAsync(string toolName, object args, string idempotencyKey, CancellationToken ct);
}

/// <summary>Sends approver notifications (Teams card / actionable email) (spec §10.2).</summary>
public interface IApprovalNotificationSender
{
    /// <summary>Sends an approval notification with Approve/Reject deep links.</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="request">The approval request.</param>
    /// <param name="approvalToken">The signed approval token embedded in the action links (§7.4).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the notification is sent.</returns>
    Task SendAsync(string conversationId, ApprovalRequest request, string approvalToken, CancellationToken ct);
}

/// <summary>
/// Validates the captured tool arguments for a specific tool before out-of-session execution
/// (spec §F2). Prevents prompt-injection-crafted arguments from reaching the tool backend without
/// a schema check at the execution boundary.
/// </summary>
public interface IToolSchemaValidator
{
    /// <summary>
    /// Validates that <paramref name="args"/> conform to the schema for <paramref name="toolName"/>.
    /// </summary>
    /// <param name="toolName">The MCP tool name.</param>
    /// <param name="args">The captured tool arguments to validate.</param>
    /// <returns>
    /// <see langword="null"/> when valid; a non-empty, human-readable error message when invalid.
    /// </returns>
    string? Validate(string toolName, object args);
}

/// <summary>
/// Receives steering and cancellation signals from the Web PubSub control channel
/// <c>ctrl:{conversationId}</c> during an in-flight <c>RunAgentTurn</c> activity (spec §F5, §11.12).
/// The activity subscribes before <c>SendAndWaitAsync</c> and unsubscribes in the finally block,
/// so the subscription lifecycle is bounded to exactly one turn.
/// </summary>
public interface IControlChannelSubscriber
{
    /// <summary>
    /// Subscribes to the control channel for the given conversation and returns a channel that
    /// delivers <see cref="ControlMessage"/> values until the turn ends.
    /// </summary>
    /// <param name="conversationId">The conversation id (maps to group <c>ctrl:{conversationId}</c>).</param>
    /// <param name="ct">Cancellation token — cancelled when the turn ends.</param>
    /// <returns>An async enumerable of control messages.</returns>
    IAsyncEnumerable<ControlMessage> SubscribeAsync(string conversationId, CancellationToken ct);
}

/// <summary>A steering or cancellation message received from the control channel (spec §11.12).</summary>
/// <param name="Type">The message type: <c>steer</c> or <c>cancel</c>.</param>
/// <param name="Message">For <c>steer</c>: the redirect message text. Null for <c>cancel</c>.</param>
public sealed record ControlMessage(string Type, string? Message);

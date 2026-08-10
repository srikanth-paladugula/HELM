namespace DurableAgent.Contracts;

/// <summary>
/// Immutable start input for a conversation orchestration (spec §4.2). The <c>ConversationId</c>
/// is the DTS <c>InstanceId</c>; <c>PinnedVersion</c> selects the orchestrator version (spec §3.2).
/// </summary>
/// <param name="ConversationId">Conversation / orchestration instance id (<c>conv-{guid:N}</c>).</param>
/// <param name="OwnerOid">Entra object id of the owning user.</param>
/// <param name="PinnedVersion">Orchestrator version pinned at start, e.g. <c>v1</c>.</param>
/// <param name="Persona">Active agent persona key; defaults to <c>base</c> (native auto-delegation, §11.8).</param>
public record AgentInput(string ConversationId, string OwnerOid, string PinnedVersion, string Persona = "base");

/// <summary>A single user message delivered into a conversation (spec §4.2).</summary>
/// <param name="Text">The user-supplied text.</param>
/// <param name="ClientMsgId">Client-supplied guid used to dedupe double-submits (§8.4).</param>
/// <param name="SentAt">When the client sent the message.</param>
public record UserMessage(string Text, string ClientMsgId, DateTimeOffset SentAt);

/// <summary>
/// The request handed to the <c>RunAgentTurn</c> activity for one turn (spec §4.2). Large text
/// travels as <see cref="PayloadRef"/>; the per-user GitHub token is never carried here (§16).
/// </summary>
/// <param name="Oid">Entra object id of the user (the only identity that crosses the boundary).</param>
/// <param name="ConversationId">Conversation / instance id.</param>
/// <param name="TurnId">Monotonic turn id (<c>turn-{conversationId}-{n}</c>).</param>
/// <param name="Persona">Active persona key for this turn.</param>
/// <param name="Prompt">The user prompt payload.</param>
/// <param name="MemoryDigest">The rehydration digest payload (checkpoint + facts + recent turns).</param>
/// <param name="IdempotencyKey">Replay-stable key gating the turn's mutating steps (§9.3).</param>
public record TurnRequest(
    string Oid, string ConversationId, string TurnId, string Persona,
    PayloadRef Prompt, PayloadRef MemoryDigest, string IdempotencyKey);

/// <summary>
/// The result of one agent turn (spec §4.2). Tool calls/responses are NOT carried here — they are
/// emitted directly to the observability store as <see cref="ToolInvocation"/> telemetry (audit-only, §15.4).
/// </summary>
/// <param name="AssistantText">The user-facing assistant reply payload.</param>
/// <param name="Summary">A short milestone summary for durable custom status.</param>
/// <param name="NeedsApproval">Whether the turn requested a high-impact action requiring durable approval.</param>
/// <param name="ApprovalRequest">The captured approval request when <paramref name="NeedsApproval"/> is true.</param>
/// <param name="HandoffTo">v2 durable hand-off target persona (ignored in v1, §8.5).</param>
/// <param name="HandoffPayload">v2 durable hand-off payload (ignored in v1, §8.5).</param>
/// <param name="FollowupAt">When the orchestrator should seed a follow-up turn, if any.</param>
/// <param name="Terminal">Whether the conversation reached a terminal state.</param>
/// <param name="Facts">Typed facts extracted by the turn envelope (§11.6).</param>
/// <param name="CheckpointId">The SDK checkpoint id if the session compacted this turn (§11.5).</param>
/// <param name="CheckpointTitle">The checkpoint title, if any.</param>
/// <param name="CheckpointSummary">SDK-native summary or envelope fallback for rehydration (§11.5/§11.6).</param>
public record TurnResult(
    PayloadRef AssistantText, string Summary,
    bool NeedsApproval, ApprovalRequest? ApprovalRequest,
    string? HandoffTo, PayloadRef? HandoffPayload,
    DateTimeOffset? FollowupAt, bool Terminal,
    IReadOnlyList<MemoryFact> Facts,
    string? CheckpointId, string? CheckpointTitle, string? CheckpointSummary);

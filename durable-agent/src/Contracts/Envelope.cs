namespace DurableAgent.Contracts;

/// <summary>How a turn's facts are extracted.</summary>
public enum FactExtractionMode
{
    /// <summary>Facts come from the turn envelope (default; no extra model call).</summary>
    Inline,

    /// <summary>A separate structured-output extraction call after the turn (higher fidelity, +1 call).</summary>
    DedicatedPass,
}

/// <summary>
/// Control-flow directives returned by the model at the end of a turn. Parsed by
/// <c>ParseTurnEnvelope</c> and consumed by the orchestrator.
/// </summary>
/// <param name="NeedsApproval">Whether a high-impact action needs durable approval.</param>
/// <param name="Approval">The captured approval request, if any.</param>
/// <param name="HandoffTo">v2 durable hand-off target persona (ignored in v1).</param>
/// <param name="HandoffPayload">v2 durable hand-off payload (ignored in v1).</param>
/// <param name="FollowupAt">When to seed a follow-up turn, if any.</param>
/// <param name="Terminal">Whether the conversation reached a terminal state.</param>
public record DirectiveBlock(
    bool NeedsApproval, ApprovalRequest? Approval,
    string? HandoffTo, PayloadRef? HandoffPayload,
    DateTimeOffset? FollowupAt, bool Terminal);

/// <summary>
/// The single structured-output object returned at the end of each turn. Carries the
/// reply, control directives, facts to persist, and a fallback checkpoint summary — all from one
/// <c>sendAndWait</c> (no second model call by default).
/// </summary>
/// <param name="Assistant">The user-facing reply text.</param>
/// <param name="Directives">Control flow for the orchestrator.</param>
/// <param name="Facts">Typed facts to persist.</param>
/// <param name="CheckpointSummary">Fallback rehydration summary if the SDK exposes none.</param>
public record TurnEnvelope(
    string Assistant,
    DirectiveBlock Directives,
    IReadOnlyList<MemoryFact> Facts,
    string CheckpointSummary);

/// <summary>
/// An agent's identity: system prompt + the MCP tools it may use + model + extraction
/// policy. Maps 1:1 to an SDK <c>customAgent</c>.
/// </summary>
/// <param name="Key">Agent name (<c>base</c> | <c>billing-specialist</c>); maps to <c>customAgent.name</c>.</param>
/// <param name="Description">Drives runtime intent-matching; maps to <c>customAgent.description</c>.</param>
/// <param name="SystemPrompt">Maps to <c>customAgent.prompt</c>.</param>
/// <param name="AllowedTools">Least-privilege tool allow-list; maps to <c>customAgent.tools</c> (null = all).</param>
/// <param name="Skills">Preloaded prompt modules; maps to <c>customAgent.skills</c>.</param>
/// <param name="McpServers">Per-agent MCP servers; maps to <c>customAgent.mcpServers</c>.</param>
/// <param name="Infer">Whether the runtime may auto-select this agent; maps to <c>customAgent.infer</c>.</param>
/// <param name="Model">The model to use, e.g. <c>gpt-4.1</c>.</param>
/// <param name="FactExtraction">The fact-extraction mode for this agent.</param>
public record AgentProfile(
    string Key,
    string Description,
    string SystemPrompt,
    IReadOnlyList<string>? AllowedTools,
    IReadOnlyList<string> Skills,
    IReadOnlyDictionary<string, object>? McpServers,
    bool Infer,
    string Model,
    FactExtractionMode FactExtraction);

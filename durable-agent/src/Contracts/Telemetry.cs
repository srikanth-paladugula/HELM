namespace DurableAgent.Contracts;

/// <summary>
/// One inner-loop tool call captured from the SDK's OpenTelemetry spans (spec §4.5, §15.2) and
/// emitted to the observability store ONLY (App Insights + audit Blob). Never persisted to the
/// durable entity and never re-injected into context (audit/compliance only).
/// </summary>
/// <param name="ToolCallId">The SDK tool-call id.</param>
/// <param name="ToolName">The invoked tool name.</param>
/// <param name="McpServer">The MCP server that served the tool.</param>
/// <param name="Mutating">Whether the tool is a mutating (high-impact) tool.</param>
/// <param name="IdempotencyKey">The idempotency key forwarded for mutating calls, if any.</param>
/// <param name="DurationMs">Tool execution duration in milliseconds.</param>
/// <param name="Success">Whether the tool call succeeded.</param>
/// <param name="AuditBlobUri">Pointer to the audit blob holding large request/response bodies, if any.</param>
public record ToolInvocation(
    string ToolCallId, string ToolName, string McpServer, bool Mutating,
    string? IdempotencyKey, int DurationMs, bool Success,
    string? AuditBlobUri);

/// <summary>
/// Per-turn telemetry rollup emitted to App Insights with full correlation (spec §4.5, §15.1).
/// </summary>
/// <param name="ConversationId">Conversation / instance id.</param>
/// <param name="InstanceId">DTS orchestration instance id.</param>
/// <param name="TurnId">The turn id.</param>
/// <param name="SessionId">The Copilot session id.</param>
/// <param name="Oid">Entra object id of the user.</param>
/// <param name="PromptTokens">Prompt token count from the <c>assistant.usage</c> event.</param>
/// <param name="CompletionTokens">Completion token count from the <c>assistant.usage</c> event.</param>
/// <param name="ApiEndpoint">The model API endpoint from the <c>assistant.usage</c> event.</param>
/// <param name="Compaction">The compaction event if the SDK checkpointed this turn (§4.6).</param>
/// <param name="Tools">The tool invocations observed during the turn.</param>
public record TurnTelemetry(
    string ConversationId, string InstanceId, string TurnId,
    string SessionId, string Oid,
    int PromptTokens, int CompletionTokens,
    string ApiEndpoint,
    CompactionEvent? Compaction,
    IReadOnlyList<ToolInvocation> Tools);

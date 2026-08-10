using DurableAgent.Contracts;

namespace DurableAgent.Worker.Copilot;

/// <summary>
/// A neutral inner-loop tool-call event projected from the SDK's telemetry/hook stream (spec §11.4).
/// The concrete adapter maps SDK events to this shape; the mapper below turns it into a durable-safe,
/// audit-only <see cref="ToolInvocation"/> (§4.5, §15.4).
/// </summary>
/// <param name="ToolCallId">The SDK tool-call id.</param>
/// <param name="ToolName">The invoked tool name.</param>
/// <param name="McpServer">The MCP server that served the tool.</param>
/// <param name="Mutating">Whether the tool is mutating (high-impact).</param>
/// <param name="IdempotencyKey">The idempotency key forwarded for mutating calls, if any.</param>
/// <param name="DurationMs">Tool execution duration in milliseconds.</param>
/// <param name="Success">Whether the tool call succeeded.</param>
/// <param name="AuditBlobUri">Pointer to the audit blob for large bodies, set by <c>onPostToolUse</c>.</param>
public sealed record ToolCallEvent(
    string ToolCallId, string ToolName, string McpServer, bool Mutating,
    string? IdempotencyKey, int DurationMs, bool Success, string? AuditBlobUri);

/// <summary>
/// Maps SDK tool-call events to <see cref="ToolInvocation"/> telemetry (spec §11.4). Metadata only —
/// bodies live in the audit Blob and are never placed in the durable entity or re-injected (§15.4).
/// </summary>
public static class CopilotTelemetryMapper
{
    /// <summary>Projects a tool-call event to a durable-safe tool invocation record.</summary>
    /// <param name="toolCall">The neutral tool-call event.</param>
    /// <returns>The tool invocation telemetry.</returns>
    public static ToolInvocation ToInvocation(ToolCallEvent toolCall)
    {
        ArgumentNullException.ThrowIfNull(toolCall);
        return new ToolInvocation(
            toolCall.ToolCallId, toolCall.ToolName, toolCall.McpServer, toolCall.Mutating,
            toolCall.IdempotencyKey, toolCall.DurationMs, toolCall.Success, toolCall.AuditBlobUri);
    }
}

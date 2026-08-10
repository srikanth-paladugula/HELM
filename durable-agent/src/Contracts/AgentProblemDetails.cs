namespace DurableAgent.Contracts;

/// <summary>
/// The RFC 7807 <c>application/problem+json</c> error shape returned by the API (spec §3.3).
/// Internal failures map to <see cref="TraceId"/> only — never stack traces to clients.
/// </summary>
/// <param name="Type">A URI reference identifying the problem type (<c>https://errors.agent/&lt;slug&gt;</c>).</param>
/// <param name="Title">A short, human-readable summary of the problem.</param>
/// <param name="Status">The HTTP status code.</param>
/// <param name="Detail">A human-readable explanation specific to this occurrence.</param>
/// <param name="ConversationId">The related conversation id, when applicable.</param>
/// <param name="TraceId">The trace id for correlating with server-side telemetry.</param>
public record AgentProblemDetails(
    string Type, string Title, int Status,
    string? Detail, string? ConversationId, string? TraceId);

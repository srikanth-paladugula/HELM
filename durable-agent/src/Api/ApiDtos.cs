namespace DurableAgent.Api;

/// <summary>Body for <c>POST /chat</c> (spec §5).</summary>
/// <param name="ConversationId">The target conversation id.</param>
/// <param name="Message">The user message text.</param>
/// <param name="ClientMsgId">Client-supplied dedupe id.</param>
public sealed record ChatRequest(string ConversationId, string Message, string ClientMsgId);

/// <summary>Body for <c>POST /conversations/{id}/steer</c> (spec §5).</summary>
/// <param name="Message">The redirect message injected into the current turn.</param>
public sealed record SteerRequest(string Message);

/// <summary>Body for <c>POST /conversations/{id}/cancel</c> (spec §5).</summary>
/// <param name="Scope">Cancel scope: <c>turn</c> (default) or <c>conversation</c>.</param>
public sealed record CancelRequest(string? Scope);

/// <summary>Body for <c>POST /approvals/{approvalId}</c> (spec §5).</summary>
/// <param name="Token">The signed approval token.</param>
/// <param name="Approved">The decision.</param>
/// <param name="Comment">Optional comment.</param>
public sealed record ApprovalDecisionRequest(string Token, bool Approved, string? Comment);

/// <summary>Body for <c>PATCH /conversations/{id}</c> (spec §5.1).</summary>
/// <param name="Title">The new title.</param>
public sealed record RenameRequest(string Title);

/// <summary>Body for <c>DELETE /conversations/{id}</c> (spec §5.1).</summary>
/// <param name="Purge">When true, escalate to a GDPR hard-purge.</param>
public sealed record DeleteRequest(bool Purge);

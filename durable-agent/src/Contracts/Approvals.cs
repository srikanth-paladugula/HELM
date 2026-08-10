namespace DurableAgent.Contracts;

/// <summary>
/// A captured high-impact tool call awaiting a human decision (spec §4.3). <c>ToolName</c> and
/// <c>Args</c> are captured from the SDK <c>permission.requested</c> event (§8.4) so the orchestrator
/// can replay the exact call via <c>IToolInvoker</c> after approval.
/// </summary>
/// <param name="ApprovalId">Replay-stable approval id (<c>appr-{guid:N}</c>, via <c>ctx.NewGuid()</c>).</param>
/// <param name="ToolName">The tool the model wants to invoke.</param>
/// <param name="Args">The exact captured tool arguments.</param>
/// <param name="Summary">A human-readable description of the requested action.</param>
/// <param name="ApproverOid">Entra object id of the required approver.</param>
/// <param name="RequestedAt">When the approval was requested.</param>
/// <param name="Sla">How long the approver has before escalation/expiry.</param>
public record ApprovalRequest(
    string ApprovalId, string ToolName, object Args, string Summary,
    string ApproverOid, DateTimeOffset RequestedAt, TimeSpan Sla);

/// <summary>An approver's decision on an <see cref="ApprovalRequest"/> (spec §4.3).</summary>
/// <param name="Approved">True to approve, false to reject.</param>
/// <param name="By">Identity (oid) of the deciding approver.</param>
/// <param name="Comment">Optional free-text comment.</param>
/// <param name="DecidedAt">When the decision was made.</param>
public record ApprovalDecision(bool Approved, string By, string? Comment, DateTimeOffset DecidedAt);

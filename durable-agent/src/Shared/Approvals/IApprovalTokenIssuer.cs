using DurableAgent.Contracts;

namespace DurableAgent.Shared.Approvals;

/// <summary>The verified claims recovered from an approval token (spec §7.4).</summary>
/// <param name="ConversationId">The conversation id.</param>
/// <param name="ApprovalId">The approval id.</param>
/// <param name="ApproverOid">The required approver's object id.</param>
public sealed record ApprovalTokenClaims(string ConversationId, string ApprovalId, string ApproverOid);

/// <summary>
/// Issues and verifies the signed approval token embedded in notification action links (spec §7.4).
/// The token authorizes an approver's decision even though they may not own the conversation; the
/// API checks the token's <c>approverOid</c> against the caller (§6.2).
/// </summary>
public interface IApprovalTokenIssuer
{
    /// <summary>Issues a signed approval token for a request.</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <param name="request">The approval request.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The signed token.</returns>
    public Task<string> IssueAsync(string conversationId, ApprovalRequest request, CancellationToken ct);

    /// <summary>Verifies a token and returns its claims, or <see langword="null"/> if invalid/expired.</summary>
    /// <param name="token">The signed token.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The claims when valid; otherwise <see langword="null"/>.</returns>
    public Task<ApprovalTokenClaims?> VerifyAsync(string token, CancellationToken ct);
}

namespace DurableAgent.Worker.Guards;

/// <summary>
/// Runaway guards (spec Appendix C / 13b): brakes that stop a conversation or turn from consuming
/// unbounded tool calls or turns. Pure predicates so they are trivially testable and deterministic.
/// </summary>
public static class RunawayGuard
{
    /// <summary>Whether the per-turn tool-call budget is exceeded.</summary>
    /// <param name="toolCallCount">Tool calls used so far in the turn.</param>
    /// <param name="maxToolCallsPerTurn">The per-turn tool-call cap.</param>
    /// <returns><see langword="true"/> when the count exceeds the cap.</returns>
    public static bool IsToolBudgetExceeded(int toolCallCount, int maxToolCallsPerTurn) =>
        toolCallCount > maxToolCallsPerTurn;

    /// <summary>Whether the per-conversation turn budget is exhausted.</summary>
    /// <param name="turnIndex">The 1-based turn index about to run.</param>
    /// <param name="maxTurnsPerConversation">The per-conversation turn cap.</param>
    /// <returns><see langword="true"/> when the turn index exceeds the cap.</returns>
    public static bool IsConversationExhausted(int turnIndex, int maxTurnsPerConversation) =>
        turnIndex > maxTurnsPerConversation;

    /// <summary>Whether the per-conversation premium-request (cost) budget is exceeded.</summary>
    /// <param name="premiumRequestsUsed">Premium requests consumed so far.</param>
    /// <param name="maxPremiumRequests">The per-conversation premium-request cap.</param>
    /// <returns><see langword="true"/> when usage exceeds the cap.</returns>
    public static bool IsCostBudgetExceeded(int premiumRequestsUsed, int maxPremiumRequests) =>
        premiumRequestsUsed > maxPremiumRequests;
}

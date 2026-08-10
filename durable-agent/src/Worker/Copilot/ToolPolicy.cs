namespace DurableAgent.Worker.Copilot;

/// <summary>The decision returned by the <c>onPreToolUse</c> hook (spec §11.11).</summary>
public enum ToolAccess
{
    /// <summary>Allow the tool to run in-session.</summary>
    Allow,

    /// <summary>Deny the tool (blocked or routed to durable approval).</summary>
    Deny,

    /// <summary>Ask the user in-session (short confirmation).</summary>
    Ask,
}

/// <summary>The exact tool call captured for a durable approval (spec §8.4, §11.11.1).</summary>
/// <param name="ToolName">The tool the model wanted to invoke.</param>
/// <param name="Args">The exact captured tool arguments.</param>
public sealed record CapturedToolCall(string ToolName, object? Args);

/// <summary>The outcome of evaluating a tool call against policy (spec §11.11).</summary>
/// <param name="Permission">Allow/Deny/Ask.</param>
/// <param name="RequiresDurableApproval">Whether the denial routes to the durable approval gate.</param>
/// <param name="Captured">The captured tool call when routing to durable approval.</param>
/// <param name="Reason">A human-readable reason for the decision.</param>
public sealed record PreToolUseDecision(
    ToolAccess Permission, bool RequiresDurableApproval, CapturedToolCall? Captured, string? Reason);

/// <summary>
/// The <c>onPreToolUse</c> enforcement core (spec §11.11): a hard allow-list gate plus a deny of
/// high-impact mutating tools, capturing the exact call so the orchestrator can run the durable
/// approval gate (§8.4) and execute it via <c>IToolInvoker</c> after approval (§11.11.1). Pure logic
/// so it is unit-testable without the SDK.
/// </summary>
public sealed class ToolPolicy
{
    private readonly HashSet<string>? _allowed;
    private readonly HashSet<string> _highImpact;
    private readonly int _maxToolCallsPerTurn;
    private int _toolCallCount;

    /// <summary>Initializes the policy.</summary>
    /// <param name="allowedTools">Least-privilege allow-list (null = allow all).</param>
    /// <param name="highImpactTools">Tools that require durable approval before executing.</param>
    /// <param name="maxToolCallsPerTurn">Per-turn tool-call budget (Appendix C / 13b; default unbounded).</param>
    public ToolPolicy(IReadOnlyList<string>? allowedTools, IReadOnlyCollection<string> highImpactTools, int maxToolCallsPerTurn = int.MaxValue)
    {
        _allowed = allowedTools is null
            ? null
            : new HashSet<string>(allowedTools, StringComparer.OrdinalIgnoreCase);
        _highImpact = new HashSet<string>(highImpactTools ?? [], StringComparer.OrdinalIgnoreCase);
        _maxToolCallsPerTurn = maxToolCallsPerTurn;
    }

    /// <summary>Evaluates a tool call (the <c>onPreToolUse</c> decision).</summary>
    /// <param name="toolName">The tool name the model wants to call.</param>
    /// <param name="args">The tool arguments (captured verbatim for approval).</param>
    /// <returns>The decision.</returns>
    public PreToolUseDecision Evaluate(string toolName, object? args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);

        _toolCallCount++;
        if (_toolCallCount > _maxToolCallsPerTurn)
        {
            return new PreToolUseDecision(
                ToolAccess.Deny, RequiresDurableApproval: false, Captured: null,
                Reason: $"Per-turn tool-call budget ({_maxToolCallsPerTurn}) exceeded.");
        }

        if (_allowed is not null && !_allowed.Contains(toolName))
        {
            return new PreToolUseDecision(
                ToolAccess.Deny, RequiresDurableApproval: false, Captured: null,
                Reason: $"Tool '{toolName}' is not in the allow-list.");
        }

        if (_highImpact.Contains(toolName))
        {
            return new PreToolUseDecision(
                ToolAccess.Deny, RequiresDurableApproval: true,
                Captured: new CapturedToolCall(toolName, args),
                Reason: $"Tool '{toolName}' is high-impact; routing to durable approval.");
        }

        return new PreToolUseDecision(ToolAccess.Allow, RequiresDurableApproval: false, Captured: null, Reason: null);
    }
}

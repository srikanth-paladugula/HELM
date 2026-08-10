using DurableAgent.Contracts;

namespace DurableAgent.Worker.Copilot;

// The Copilot integration seam (spec §11). The rest of the worker programs against these
// interfaces; the concrete implementation wraps the GitHub Copilot .NET SDK (headless CLI over
// RuntimeConnection.ForUri, mode:"empty" — §11.2/§11.9) and is wired at deployment when a live
// CLI fleet is available. Keeping the seam here makes the turn logic, hooks, priming and envelope
// parsing fully unit-testable without a running CLI.

/// <summary>Delivery mode for an in-flight message (spec §11.12).</summary>
public enum MessageMode
{
    /// <summary>FIFO — delivered as the next turn (default).</summary>
    Enqueue,

    /// <summary>Steer — injected into the current turn.</summary>
    Immediate,
}

/// <summary>Health snapshot from the CLI (spec §11.7).</summary>
/// <param name="Healthy">Whether the replica is healthy.</param>
/// <param name="Detail">Optional detail.</param>
public sealed record CopilotStatus(bool Healthy, string? Detail);

/// <summary>Configuration for creating a Copilot session (spec §11.3, §11.8).</summary>
public sealed record SessionConfig
{
    /// <summary>Stable session id (<c>agent-{conversationId}</c>).</summary>
    public required string SessionId { get; init; }

    /// <summary>The owning conversation id (for intra-turn progress correlation, §13.2).</summary>
    public string? ConversationId { get; init; }

    /// <summary>The turn id this session serves (for grouping progress under a message, §13.2).</summary>
    public string? TurnId { get; init; }

    /// <summary>Model to use, e.g. <c>gpt-4.1</c>.</summary>
    public required string Model { get; init; }

    /// <summary>Per-user GitHub token (activity-local only; never logged or persisted, §16).</summary>
    public required string GitHubToken { get; init; }

    /// <summary>Least-privilege tool allow-list for the session (null = all).</summary>
    public IReadOnlyList<string>? AvailableTools { get; init; }

    /// <summary>System prompt for the active agent.</summary>
    public string? SystemPrompt { get; init; }

    /// <summary>Native custom agents (personas) available in-session.</summary>
    public IReadOnlyList<AgentProfile> CustomAgents { get; init; } = [];

    /// <summary>The pre-selected agent key.</summary>
    public string Agent { get; init; } = "base";

    /// <summary>Whether persistent/infinite sessions are enabled (checkpoints survive + resume).</summary>
    public bool InfiniteSessionsEnabled { get; init; } = true;

    /// <summary>Background auto-compaction threshold (CLI default 0.80).</summary>
    public double BackgroundCompactionThreshold { get; init; } = 0.80;
}

/// <summary>A live Copilot session (spec §11.3). Wraps the SDK's session in the concrete adapter.</summary>
public interface ICopilotSession : IAsyncDisposable
{
    /// <summary>The session id.</summary>
    string SessionId { get; }

    /// <summary>The on-disk session workspace path (holds <c>checkpoints/</c>, §11.5).</summary>
    string WorkspacePath { get; }

    /// <summary>Whether the session was freshly created (vs. resumed).</summary>
    bool IsNew { get; }

    /// <summary>Sends a prompt and waits for the turn to complete (<c>SendAndWaitAsync</c>).</summary>
    /// <param name="prompt">The prompt text.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The raw model response (the turn envelope JSON, §11.6).</returns>
    Task<string> SendAndWaitAsync(string prompt, CancellationToken ct);

    /// <summary>Sends an in-flight message (enqueue or steer) (spec §11.12).</summary>
    /// <param name="message">The message text.</param>
    /// <param name="mode">Delivery mode.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the message is delivered.</returns>
    Task SendAsync(string message, MessageMode mode, CancellationToken ct);

    /// <summary>Aborts the current turn (spec §11.12 cancel).</summary>
    /// <param name="reason">The abort reason.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the abort is issued.</returns>
    Task AbortAsync(string reason, CancellationToken ct);
}

/// <summary>One <c>mode:"empty"</c> client per replica (spec §11.2). Isolation is per session.</summary>
public interface ICopilotClient
{
    /// <summary>Resumes an existing session by id.</summary>
    /// <param name="sessionId">The session id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The resumed session.</returns>
    Task<ICopilotSession> ResumeSessionAsync(string sessionId, CancellationToken ct);

    /// <summary>Creates a new session from a config.</summary>
    /// <param name="config">The session configuration.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The created session.</returns>
    Task<ICopilotSession> CreateSessionAsync(SessionConfig config, CancellationToken ct);

    /// <summary>Returns a liveness snapshot (spec §11.7).</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The status.</returns>
    Task<CopilotStatus> GetStatusAsync(CancellationToken ct);

    /// <summary>Lists active session ids (for reaping, spec §11.9).</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The active session ids.</returns>
    Task<IReadOnlyList<string>> ListSessionsAsync(CancellationToken ct);

    /// <summary>Deletes a session and its on-disk workspace (spec §11.9).</summary>
    /// <param name="sessionId">The session id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the session is deleted.</returns>
    Task DeleteSessionAsync(string sessionId, CancellationToken ct);
}

/// <summary>
/// Returns a client for a conversation (spec §11.2). Applies per-<c>conversationId</c> replica
/// affinity as a warm-cache optimization only; shared Azure Files session state makes routing
/// correctness-safe regardless of replica.
/// </summary>
public interface ICopilotClientFactory
{
    /// <summary>Returns the client for a conversation.</summary>
    /// <param name="conversationId">The conversation id.</param>
    /// <returns>The Copilot client.</returns>
    ICopilotClient GetClient(string conversationId);
}

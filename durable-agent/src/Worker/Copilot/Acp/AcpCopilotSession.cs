namespace DurableAgent.Worker.Copilot.Acp;

/// <summary>
/// The turn-driving surface an <see cref="AcpCopilotSession"/> uses to talk to the shared ACP
/// connection. Implemented by <see cref="AcpCopilotClient"/>; kept as a seam so the session is
/// unit-testable without a live CLI process.
/// </summary>
internal interface IAcpTurnRunner
{
    /// <summary>Runs one prompt turn and returns the aggregated assistant text.</summary>
    Task<string> RunPromptAsync(string acpSessionId, string prompt, Action<string>? onDelta, CancellationToken ct);

    /// <summary>Sends a follow-up/steering message without owning the turn completion.</summary>
    Task SendFollowupAsync(string acpSessionId, string text, CancellationToken ct);

    /// <summary>Cancels the in-flight turn for a session.</summary>
    Task CancelAsync(string acpSessionId, CancellationToken ct);
}

/// <summary>
/// An ACP-backed <see cref="ICopilotSession"/>. Wraps one Copilot CLI conversation reached over the
/// shared ACP connection. <see cref="SendAndWaitAsync"/> issues <c>session/prompt</c> and aggregates
/// the streamed <c>agent_message_chunk</c> text (spec §11.3/§11.6).
/// </summary>
internal sealed class AcpCopilotSession : ICopilotSession
{
    private readonly IAcpTurnRunner _runner;
    private readonly string _acpSessionId;
    private readonly Action<string>? _onDelta;

    /// <summary>Initializes the session.</summary>
    /// <param name="runner">The turn runner (the owning client).</param>
    /// <param name="sessionId">The stable, worker-side session label (<c>agent-{conversationId}</c>).</param>
    /// <param name="acpSessionId">The ACP-assigned session id used on the wire.</param>
    /// <param name="workspacePath">The on-disk workspace path.</param>
    /// <param name="isNew">Whether the session was freshly created.</param>
    /// <param name="onDelta">Optional streaming delta callback.</param>
    public AcpCopilotSession(
        IAcpTurnRunner runner,
        string sessionId,
        string acpSessionId,
        string workspacePath,
        bool isNew,
        Action<string>? onDelta)
    {
        _runner = runner;
        SessionId = sessionId;
        _acpSessionId = acpSessionId;
        WorkspacePath = workspacePath;
        IsNew = isNew;
        _onDelta = onDelta;
    }

    /// <inheritdoc />
    public string SessionId { get; }

    /// <inheritdoc />
    public string WorkspacePath { get; }

    /// <inheritdoc />
    public bool IsNew { get; }

    /// <inheritdoc />
    public Task<string> SendAndWaitAsync(string prompt, CancellationToken ct) =>
        _runner.RunPromptAsync(_acpSessionId, prompt, _onDelta, ct);

    /// <inheritdoc />
    public Task SendAsync(string message, MessageMode mode, CancellationToken ct) =>
        _runner.SendFollowupAsync(_acpSessionId, message, ct);

    /// <inheritdoc />
    public Task AbortAsync(string reason, CancellationToken ct) =>
        _runner.CancelAsync(_acpSessionId, ct);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask; // Session state lives in the CLI.
}

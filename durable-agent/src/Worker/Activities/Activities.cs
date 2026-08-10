using DurableAgent.Contracts;
using DurableAgent.Shared.Approvals;
using DurableAgent.Shared.Cosmos;
using DurableAgent.Shared.Payloads;
using DurableAgent.Shared.Tokens;
using DurableAgent.Worker.Entities;

namespace DurableAgent.Worker.Activities;

/// <summary>Wraps <c>IPayloadStore.Pack</c> for large mid-turn content (spec §10.4).</summary>
public sealed class PersistArtifact
{
    private readonly IPayloadStore _payloads;

    /// <summary>Initializes the activity.</summary>
    /// <param name="payloads">The payload store.</param>
    public PersistArtifact(IPayloadStore payloads) => _payloads = payloads;

    /// <summary>Packs content into a <see cref="PayloadRef"/> (inline or blob).</summary>
    /// <param name="content">The content.</param>
    /// <param name="contentType">The content type.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The payload reference.</returns>
    public Task<PayloadRef> ExecuteAsync(string content, string contentType, CancellationToken ct) =>
        _payloads.PackAsync(content, contentType, ct);
}

/// <summary>Thin activity over the token broker refresh (spec §10.5); idempotent via the token lease.</summary>
public sealed class RefreshGitHubToken
{
    private readonly IGitHubTokenRefresher _refresher;

    /// <summary>Initializes the activity.</summary>
    /// <param name="refresher">The GitHub token refresher.</param>
    public RefreshGitHubToken(IGitHubTokenRefresher refresher) => _refresher = refresher;

    /// <summary>Refreshes and persists the user's GitHub token.</summary>
    /// <param name="oid">Entra object id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The fresh access token.</returns>
    public Task<string> ExecuteAsync(string oid, CancellationToken ct) => _refresher.RefreshAsync(oid, ct);
}

/// <summary>Sends per-turn telemetry to the observability store (spec §10.6).</summary>
public sealed class EmitTelemetry
{
    private readonly ITelemetryEmitter _emitter;

    /// <summary>Initializes the activity.</summary>
    /// <param name="emitter">The telemetry emitter.</param>
    public EmitTelemetry(ITelemetryEmitter emitter) => _emitter = emitter;

    /// <summary>Emits per-turn telemetry.</summary>
    /// <param name="telemetry">The turn telemetry.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when emitted.</returns>
    public Task ExecuteAsync(TurnTelemetry telemetry, CancellationToken ct) => _emitter.EmitAsync(telemetry, ct);
}

/// <summary>Executes an approved, high-impact tool out-of-session (spec §10.3); idempotent (C2).</summary>
public sealed class ExecuteApprovedAction
{
    private readonly IIdempotencyGate _idempotency;
    private readonly IToolInvoker _tools;
    private readonly IToolSchemaValidator _validator;

    /// <summary>Initializes the activity.</summary>
    /// <param name="idempotency">The idempotency gate.</param>
    /// <param name="tools">The out-of-session tool invoker.</param>
    /// <param name="validator">Per-tool argument schema validator (§F2).</param>
    public ExecuteApprovedAction(IIdempotencyGate idempotency, IToolInvoker tools, IToolSchemaValidator validator)
    {
        _idempotency = idempotency;
        _tools = tools;
        _validator = validator;
    }

    /// <summary>Runs the captured tool call after approval, reusing a stored result on retry.</summary>
    /// <param name="args">The execution arguments.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The tool result payload.</returns>
    public async Task<PayloadRef> ExecuteAsync(ExecuteApprovedArgs args, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);

        // Schema re-validation (§F2): validate captured args at execution time, independent of
        // model-reported directives. Prevents prompt-injection-crafted args from executing.
        var validationError = _validator.Validate(args.ToolName, args.Args);
        if (validationError is not null)
        {
            throw new InvalidOperationException(
                $"Approved-action arg validation failed for tool '{args.ToolName}': {validationError}");
        }

        var begin = await _idempotency.TryBeginAsync(args.IdempotencyKey, ct).ConfigureAwait(false);
        if (begin.Status == IdempotencyStatus.AlreadyDone && begin.Result is not null)
        {
            return begin.Result;
        }

        var result = await _tools.InvokeAsync(args.ToolName, args.Args, args.IdempotencyKey, ct).ConfigureAwait(false);
        await _idempotency.CompleteAsync(args.IdempotencyKey, result, ct).ConfigureAwait(false);
        return result;
    }
}

/// <summary>Arguments for <see cref="ExecuteApprovedAction"/> (spec §10.3).</summary>
/// <param name="ToolName">The captured tool name.</param>
/// <param name="Args">The captured tool arguments.</param>
/// <param name="IdempotencyKey">The replay-stable idempotency key.</param>
public sealed record ExecuteApprovedArgs(string ToolName, object Args, string IdempotencyKey);

/// <summary>Sends an approver notification (spec §10.2); at-least-once, safe to retry.</summary>
public sealed class NotifyApprover
{
    private readonly IApprovalTokenIssuer _tokens;
    private readonly IApprovalNotificationSender _sender;

    /// <summary>Initializes the activity.</summary>
    /// <param name="tokens">The approval token issuer.</param>
    /// <param name="sender">The notification sender.</param>
    public NotifyApprover(IApprovalTokenIssuer tokens, IApprovalNotificationSender sender)
    {
        _tokens = tokens;
        _sender = sender;
    }

    /// <summary>Issues a signed approval token and sends the notification.</summary>
    /// <param name="args">The notify arguments.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the notification is sent.</returns>
    public async Task ExecuteAsync(NotifyArgs args, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);
        var token = await _tokens.IssueAsync(args.ConversationId, args.Request, ct).ConfigureAwait(false);
        await _sender.SendAsync(args.ConversationId, args.Request, token, ct).ConfigureAwait(false);
    }
}

/// <summary>Arguments for <see cref="NotifyApprover"/> (spec §10.2).</summary>
/// <param name="ConversationId">The conversation id.</param>
/// <param name="Request">The approval request.</param>
public sealed record NotifyArgs(string ConversationId, ApprovalRequest Request);

/// <summary>Arguments for <see cref="PersistTranscript"/> (spec §10.8).</summary>
/// <param name="ConversationId">The conversation id.</param>
/// <param name="OwnerOid">The owner object id.</param>
/// <param name="TurnId">The turn id.</param>
/// <param name="Index">The turn index.</param>
/// <param name="User">The user message.</param>
/// <param name="Result">The turn result.</param>
public sealed record TranscriptArgs(
    string ConversationId, string OwnerOid, string TurnId, int Index, UserMessage User, TurnResult Result);

/// <summary>
/// Idempotently persists the turn's user + assistant messages to the Cosmos conversation store and
/// updates the conversation metadata (spec §10.8). Tool bodies are never written here (§15.4).
/// </summary>
public sealed class PersistTranscript
{
    private readonly ITranscriptStore _transcript;
    private readonly IConversationStore _conversations;
    private readonly IPayloadStore _payloads;
    private readonly TimeProvider _time;

    /// <summary>Initializes the activity.</summary>
    /// <param name="transcript">The transcript store.</param>
    /// <param name="conversations">The conversation store.</param>
    /// <param name="payloads">The payload store.</param>
    /// <param name="time">The time provider.</param>
    public PersistTranscript(
        ITranscriptStore transcript,
        IConversationStore conversations,
        IPayloadStore payloads,
        TimeProvider time)
    {
        _transcript = transcript;
        _conversations = conversations;
        _payloads = payloads;
        _time = time;
    }

    /// <summary>Writes the user + assistant messages and updates conversation metadata.</summary>
    /// <param name="args">The transcript arguments.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when persisted.</returns>
    public async Task ExecuteAsync(TranscriptArgs args, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);

        var userBody = await _payloads.PackAsync(args.User.Text, "text/plain", ct).ConfigureAwait(false);
        var userMsg = new MessageRecord($"{args.TurnId}-user", args.ConversationId, args.Index * 2, "user", userBody, args.User.SentAt);
        var assistantMsg = new MessageRecord($"{args.TurnId}-assistant", args.ConversationId, (args.Index * 2) + 1, "assistant", args.Result.AssistantText, _time.GetUtcNow());

        await _transcript.AppendAsync(userMsg, ct).ConfigureAwait(false);
        await _transcript.AppendAsync(assistantMsg, ct).ConfigureAwait(false);

        var existing = await _conversations.GetAsync(args.OwnerOid, args.ConversationId, ct).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var summary = existing is null
            ? new ConversationSummary(args.ConversationId, args.OwnerOid, DeriveTitle(args.User.Text), "active", now, now, 1)
            : existing with
            {
                LastActivityAt = now,
                TurnCount = existing.TurnCount + 1,
                Title = existing.Title ?? DeriveTitle(args.User.Text),
            };
        await _conversations.UpsertAsync(summary, ct).ConfigureAwait(false);
    }

    private static string DeriveTitle(string text) => text.Length <= 60 ? text : text[..60];
}

using System.Text.Json;
using DurableAgent.Contracts;
using DurableAgent.Shared.Payloads;
using DurableAgent.Shared.Tokens;
using DurableAgent.Worker.Copilot;
using DurableAgent.Worker.Entities;
using Microsoft.Extensions.Logging;
namespace DurableAgent.Worker.Activities;

/// <summary>
/// The only Copilot caller (spec §10.1). Runs one turn: idempotency gate, per-user token fetch,
/// payload unpack, session resume/create + digest priming, <c>SendAndWaitAsync</c>, envelope parse,
/// telemetry, and idempotent completion. On a GitHub 401 it refreshes the token once and retries;
/// a second 401 surfaces as a terminal re-link. Structured against injected seams so it is
/// unit-testable without a live CLI or Durable Task runtime.
/// </summary>
public sealed class RunAgentTurn
{
    /// <summary>The turn-envelope instruction appended to every agent system prompt (spec §11.6).</summary>
    public const string EnvelopeInstruction =
        "\n\nEnd every turn by emitting the turn-envelope JSON. Put your user-facing reply in " +
        "`assistant`. In `facts`, record durable facts a later turn would need — entities, decisions, " +
        "open tasks, and resource IDs you created — never secrets or tool-response bodies. In " +
        "`checkpointSummary`, write a concise running summary of the conversation so far (<=4000 chars).";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IIdempotencyGate _idempotency;
    private readonly ITokenBroker _tokenBroker;
    private readonly IGitHubTokenRefresher _refresher;
    private readonly IPayloadStore _payloads;
    private readonly ICopilotClientFactory _factory;
    private readonly IProfileProvider _profiles;
    private readonly IStreamPublisher _stream;
    private readonly IProgressPublisher _progress;
    private readonly ITelemetryEmitter _telemetry;
    private readonly IControlChannelSubscriber _controlChannel;
    private readonly ILogger<RunAgentTurn> _logger;

    /// <summary>Initializes the activity.</summary>
    /// <param name="idempotency">The idempotency gate.</param>
    /// <param name="tokenBroker">The per-user token broker.</param>
    /// <param name="refresher">The GitHub token refresher (for the 401 path).</param>
    /// <param name="payloads">The payload store.</param>
    /// <param name="factory">The Copilot client factory.</param>
    /// <param name="profiles">The agent profile provider.</param>
    /// <param name="stream">The streaming publisher.</param>
    /// <param name="progress">The intra-turn progress publisher (§13.2).</param>
    /// <param name="telemetry">The telemetry emitter.</param>
    /// <param name="controlChannel">
    /// The control channel subscriber for in-flight steer/cancel signals (§F5, §11.12). Subscribed
    /// immediately before <c>SendAndWaitAsync</c> and unsubscribed in the finally block.
    /// </param>
    /// <param name="logger">The logger used to surface non-fatal control-channel errors (§Q10).</param>
    public RunAgentTurn(
        IIdempotencyGate idempotency,
        ITokenBroker tokenBroker,
        IGitHubTokenRefresher refresher,
        IPayloadStore payloads,
        ICopilotClientFactory factory,
        IProfileProvider profiles,
        IStreamPublisher stream,
        IProgressPublisher progress,
        ITelemetryEmitter telemetry,
        IControlChannelSubscriber controlChannel,
        ILogger<RunAgentTurn> logger)
    {
        _idempotency = idempotency;
        _tokenBroker = tokenBroker;
        _refresher = refresher;
        _payloads = payloads;
        _factory = factory;
        _profiles = profiles;
        _stream = stream;
        _progress = progress;
        _telemetry = telemetry;
        _controlChannel = controlChannel;
        _logger = logger;
    }

    /// <summary>Runs one agent turn.</summary>
    /// <param name="request">The turn request.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The turn result.</returns>
    public async Task<TurnResult> ExecuteAsync(TurnRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 1. Idempotency — a retried turn never makes a second SendAndWait (spec §10.1, §21.3).
        var begin = await _idempotency.TryBeginAsync(request.IdempotencyKey, ct).ConfigureAwait(false);
        if (begin.Status == IdempotencyStatus.AlreadyDone && begin.Result is not null)
        {
            return await DeserializeResultAsync(begin.Result, ct).ConfigureAwait(false);
        }

        // Surface a "working" milestone so the UI shows background processing immediately (§13.2).
        await _progress.MilestoneAsync(request.ConversationId, request.TurnId, "Working on your request", ct).ConfigureAwait(false);

        // 2-3. Token (never logged) + unpack payloads.
        var token = await _tokenBroker.GetUsableTokenAsync(request.Oid, ct).ConfigureAwait(false);
        var digest = await ReadDigestAsync(request.MemoryDigest, ct).ConfigureAwait(false);
        var prompt = await _payloads.UnpackAsync(request.Prompt, ct).ConfigureAwait(false);

        // 4-6. Client + session (resume, else create + prime).
        var profile = _profiles.GetProfile(request.Persona);
        var client = _factory.GetClient(request.ConversationId);
        var sessionId = SessionId(request.ConversationId);

        var session = await ResumeOrCreateAsync(client, sessionId, profile, token, request, ct).ConfigureAwait(false);
        try
        {
            // 5a. Subscribe to the control channel for steer/cancel signals before SendAndWait
            // (§F5, §11.12). A CancellationTokenSource lets the control-channel loop abort the turn.
            using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var controlTask = ProcessControlChannelAsync(session, request.ConversationId, turnCts);

            string response;
            try
            {
                response = await SendWithRetriesAsync(client, session, sessionId, profile, request, digest, prompt, turnCts.Token).ConfigureAwait(false);
            }
            finally
            {
                // Cancel the control channel listener regardless of how the turn ends.
                await turnCts.CancelAsync().ConfigureAwait(false);
                try { await controlTask.ConfigureAwait(false); } catch (OperationCanceledException) { /* expected */ }
            }

            // 7. Turn complete — signal idle to the stream group (deltas stream from the SDK adapter).
            await _stream.PublishIdleAsync(request.ConversationId, ct).ConfigureAwait(false);

            // 9-12. Parse envelope + build result.
            var envelope = TurnEnvelopeParser.Parse(response).Envelope;
            await EmitTurnTelemetryAsync(request, sessionId, ct).ConfigureAwait(false);
            var result = await BuildResultAsync(envelope, request.TurnId, ct).ConfigureAwait(false);

            // 13. Idempotent completion.
            var resultRef = await _payloads
                .PackAsync(JsonSerializer.Serialize(result, Json), "application/json", ct)
                .ConfigureAwait(false);
            await _idempotency.CompleteAsync(request.IdempotencyKey, resultRef, ct).ConfigureAwait(false);

            return result;
        }
        finally
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Listens on the control channel for the duration of a turn (§F5, §11.12). Steer signals are
    /// forwarded to the session immediately; cancel signals abort the turn via the CTS. The method
    /// completes when the CTS is cancelled (i.e. the turn ends for any reason).
    /// </summary>
    private async Task ProcessControlChannelAsync(ICopilotSession session, string conversationId, CancellationTokenSource turnCts)
    {
        try
        {
            await foreach (var msg in _controlChannel.SubscribeAsync(conversationId, turnCts.Token).ConfigureAwait(false))
            {
                if (string.Equals(msg.Type, "steer", StringComparison.OrdinalIgnoreCase) && msg.Message is not null)
                {
                    // Inject the redirect message into the current turn (best-effort; §11.12).
                    await session.SendAsync(msg.Message, MessageMode.Immediate, turnCts.Token).ConfigureAwait(false);
                }
                else if (string.Equals(msg.Type, "cancel", StringComparison.OrdinalIgnoreCase))
                {
                    // Abort the turn — SendAndWaitAsync will throw OperationCanceledException (§11.12).
                    await turnCts.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal — the turn completed and the token was cancelled.
        }
        catch (Exception ex)
        {
            // Control-channel failure is non-fatal: the turn continues but steering is unavailable
            // for this turn. Log at Warning so §15.3 alerting can detect persistent channel issues.
            _logger.LogWarning(ex,
                "Control channel error for conversation {ConversationId}; steer/cancel unavailable this turn.",
                conversationId);
        }
    }

    private async Task<string> SendWithRetriesAsync(
        ICopilotClient client, ICopilotSession session, string sessionId, AgentProfile profile,
        TurnRequest request, ConversationDigest digest, string prompt, CancellationToken ct)
    {
        // Bounded exponential backoff on model/Copilot rate limits (Appendix C / 13a). DTS remains
        // the durable long-horizon retry; this is the short in-attempt backoff.
        const int maxRateLimitRetries = 3;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await SendWithReauthAsync(client, session, sessionId, profile, request, digest, prompt, ct).ConfigureAwait(false);
            }
            catch (RateLimitedException) when (attempt < maxRateLimitRetries)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50 * (1 << attempt)), ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<string> SendWithReauthAsync(
        ICopilotClient client, ICopilotSession session, string sessionId, AgentProfile profile,
        TurnRequest request, ConversationDigest digest, string prompt, CancellationToken ct)
    {
        var effectivePrompt = session.IsNew ? PrimePromptBuilder.Build(digest, prompt) : prompt;
        try
        {
            return await session.SendAndWaitAsync(effectivePrompt, ct).ConfigureAwait(false);
        }
        catch (CopilotAuthException)
        {
            // Refresh the token once and retry on a fresh session (spec §10.1 step 14, §7.3).
            var fresh = await _refresher.RefreshAsync(request.Oid, ct).ConfigureAwait(false);
            await session.DisposeAsync().ConfigureAwait(false);

            var retrySession = await CreateAsync(client, sessionId, profile, fresh, request, ct).ConfigureAwait(false);
            var retryPrompt = retrySession.IsNew ? PrimePromptBuilder.Build(digest, prompt) : prompt;
            try
            {
                return await retrySession.SendAndWaitAsync(retryPrompt, ct).ConfigureAwait(false);
            }
            catch (CopilotAuthException ex)
            {
                throw new ReLinkRequiredException(request.Oid, "GitHub token rejected after refresh.", ex);
            }
            finally
            {
                await retrySession.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task<ICopilotSession> ResumeOrCreateAsync(
        ICopilotClient client, string sessionId, AgentProfile profile, string token, TurnRequest request, CancellationToken ct)
    {
        try
        {
            return await client.ResumeSessionAsync(sessionId, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return await CreateAsync(client, sessionId, profile, token, request, ct).ConfigureAwait(false);
        }
    }

    private async Task<ICopilotSession> CreateAsync(
        ICopilotClient client, string sessionId, AgentProfile profile, string token, TurnRequest request, CancellationToken ct)
    {
        var config = new SessionConfig
        {
            SessionId = sessionId,
            ConversationId = request.ConversationId,
            TurnId = request.TurnId,
            Model = profile.Model,
            GitHubToken = token,
            AvailableTools = profile.AllowedTools,
            SystemPrompt = profile.SystemPrompt + EnvelopeInstruction,
            CustomAgents = _profiles.All,
            Agent = request.Persona,
        };
        return await client.CreateSessionAsync(config, ct).ConfigureAwait(false);
    }

    private async Task<ConversationDigest> ReadDigestAsync(PayloadRef digestRef, CancellationToken ct)
    {
        var json = await _payloads.UnpackAsync(digestRef, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ConversationDigest(null, [], []);
        }

        return JsonSerializer.Deserialize<ConversationDigest>(json, Json) ?? new ConversationDigest(null, [], []);
    }

    private async Task<TurnResult> BuildResultAsync(TurnEnvelope envelope, string turnId, CancellationToken ct)
    {
        var assistantRef = await _payloads.PackAsync(envelope.Assistant, "text/markdown", ct).ConfigureAwait(false);

        // Surface the envelope-fallback running summary as a checkpoint so the orchestrator persists
        // it to ConversationStateEntity (spec §11.5/§11.6). Without a non-null CheckpointId the mirror
        // is never recorded, the digest checkpoint stays null, and later turns cold-start with no
        // running summary — losing cross-turn context. The id is derived from the replay-stable
        // turnId so it is stable across activity retries.
        var hasSummary = !string.IsNullOrWhiteSpace(envelope.CheckpointSummary);
        return new TurnResult(
            assistantRef,
            Summarize(envelope.Assistant),
            envelope.Directives.NeedsApproval,
            envelope.Directives.Approval,
            envelope.Directives.HandoffTo,
            envelope.Directives.HandoffPayload,
            envelope.Directives.FollowupAt,
            envelope.Directives.Terminal,
            envelope.Facts,
            CheckpointId: hasSummary ? $"chk-{turnId}" : null,
            CheckpointTitle: hasSummary ? "running-summary" : null,
            CheckpointSummary: envelope.CheckpointSummary);
    }

    private async Task<TurnResult> DeserializeResultAsync(PayloadRef stored, CancellationToken ct)
    {
        var json = await _payloads.UnpackAsync(stored, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<TurnResult>(json, Json)
            ?? throw new InvalidOperationException("Stored idempotent TurnResult could not be deserialized.");
    }

    private async Task EmitTurnTelemetryAsync(TurnRequest request, string sessionId, CancellationToken ct)
    {
        // Token/usage counts and the tool trace come from the SDK telemetry listener in the live
        // adapter (§11.4); here we emit correlation-complete metadata only.
        var telemetry = new TurnTelemetry(
            request.ConversationId, request.ConversationId, request.TurnId, sessionId, request.Oid,
            PromptTokens: 0, CompletionTokens: 0, ApiEndpoint: string.Empty, Compaction: null, Tools: []);
        await _telemetry.EmitAsync(telemetry, ct).ConfigureAwait(false);
    }

    private static string SessionId(string conversationId) => "agent-" + conversationId;

    private static string Summarize(string assistant) =>
        assistant.Length <= 120 ? assistant : assistant[..120];
}

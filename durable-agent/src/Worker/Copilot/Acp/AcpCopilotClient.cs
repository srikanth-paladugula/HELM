using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using DurableAgent.Worker.Activities;
using Microsoft.Extensions.Logging;

namespace DurableAgent.Worker.Copilot.Acp;

/// <summary>
/// An <see cref="ICopilotClient"/> backed by a single GitHub Copilot CLI process running as an ACP
/// server (<c>copilot --acp --stdio</c>). One process serves many sessions; each turn opens a fresh
/// ACP session and primes context from the conversation digest (worker-side session resume by our own
/// id is not part of ACP, so <see cref="ResumeSessionAsync"/> defers to create — spec §11.3). The
/// class also implements <see cref="IAcpTurnRunner"/> to drive prompt turns for its sessions.
/// </summary>
internal sealed class AcpCopilotClient : ICopilotClient, IAcpTurnRunner, IAsyncDisposable
{
    private const int ProtocolVersion = 1;

    /// <summary>Flush the coalesced reasoning buffer once it reaches this many characters.</summary>
    private const int ReasoningFlushChars = 160;

    private readonly AcpConnection _connection;
    private readonly CopilotCliOptions _options;
    private readonly ILogger _logger;
    private readonly IProgressPublisher _progress;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly ConcurrentDictionary<string, StringBuilder> _collectors = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Action<string>> _deltaSinks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ProgressContext> _progressContexts = new(StringComparer.Ordinal);
    private bool _initialized;

    /// <summary>Initializes the client over a started ACP connection.</summary>
    /// <param name="connection">The ACP stdio connection (already started).</param>
    /// <param name="options">The CLI options.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="progress">The intra-turn progress publisher (§13.2).</param>
    public AcpCopilotClient(AcpConnection connection, CopilotCliOptions options, ILogger logger, IProgressPublisher progress)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _progress = progress ?? throw new ArgumentNullException(nameof(progress));
        _connection.OnNotification = HandleNotification;
        _connection.OnRequest = HandleRequestAsync;
    }

    /// <summary>Per-ACP-session correlation + coalescing state for intra-turn progress (§13.2).</summary>
    private sealed class ProgressContext(string conversationId, string turnId)
    {
        public string ConversationId { get; } = conversationId;
        public string TurnId { get; } = turnId;
        public StringBuilder Reasoning { get; } = new();
        public string? LastPlan { get; set; }

        /// <summary>Human-readable tool titles keyed by ACP <c>toolCallId</c>. ACP sends the title on
        /// the initial <c>tool_call</c> but usually omits it on <c>tool_call_update</c>, so we cache it
        /// here to keep the finished/failed phase from falling back to the opaque call id.</summary>
        public Dictionary<string, string> ToolTitles { get; } = new(StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public async Task<ICopilotSession> ResumeSessionAsync(string sessionId, CancellationToken ct)
    {
        // ACP assigns its own session ids and we keep no persistent worker-id -> ACP-id map, so we
        // cannot resume by our stable label. Signal a miss; RunAgentTurn falls back to create + prime.
        await Task.Yield();
        throw new InvalidOperationException($"ACP session '{sessionId}' cannot be resumed by worker id; create + prime instead.");
    }

    /// <inheritdoc />
    public async Task<ICopilotSession> CreateSessionAsync(SessionConfig config, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(config);
        await EnsureInitializedAsync(ct).ConfigureAwait(false);

        var cwd = string.IsNullOrWhiteSpace(_options.WorkspaceRoot)
            ? Directory.GetCurrentDirectory()
            : _options.WorkspaceRoot;

        var result = await _connection.RequestAsync(
            "session/new",
            new JsonObject
            {
                ["cwd"] = cwd,
                ["mcpServers"] = new JsonArray(),
            },
            ct).ConfigureAwait(false);

        var acpSessionId = (result as JsonObject)?["sessionId"]?.GetValue<string>()
            ?? throw new InvalidOperationException("ACP session/new returned no sessionId.");

        // Correlate this ACP session with its conversation + turn so streamed updates (reasoning,
        // tool calls, plan) can be surfaced as intra-turn progress (§13.2). One session == one turn.
        if (config.ConversationId is { Length: > 0 } cid && config.TurnId is { Length: > 0 } tid)
        {
            _progressContexts[acpSessionId] = new ProgressContext(cid, tid);
        }

        return new AcpCopilotSession(this, config.SessionId, acpSessionId, cwd, isNew: true, onDelta: null);
    }

    /// <inheritdoc />
    public Task<CopilotStatus> GetStatusAsync(CancellationToken ct) =>
        Task.FromResult(new CopilotStatus(_initialized, _initialized ? "acp-ready" : "not-initialized"));

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListSessionsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    /// <inheritdoc />
    public Task DeleteSessionAsync(string sessionId, CancellationToken ct) => Task.CompletedTask;

    async Task<string> IAcpTurnRunner.RunPromptAsync(string acpSessionId, string prompt, Action<string>? onDelta, CancellationToken ct)
    {
        var collector = new StringBuilder();
        _collectors[acpSessionId] = collector;
        if (onDelta is not null)
        {
            _deltaSinks[acpSessionId] = onDelta;
        }

        try
        {
            var promptParams = new JsonObject
            {
                ["sessionId"] = acpSessionId,
                ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = prompt }),
            };

            try
            {
                _ = await _connection.RequestAsync("session/prompt", promptParams, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await SafeCancelAsync(acpSessionId).ConfigureAwait(false);
                throw;
            }
            catch (AcpRpcException ex)
            {
                throw MapError(ex);
            }

            return collector.ToString();
        }
        finally
        {
            FlushReasoning(acpSessionId);
            _collectors.TryRemove(acpSessionId, out _);
            _deltaSinks.TryRemove(acpSessionId, out _);
            _progressContexts.TryRemove(acpSessionId, out _);
        }
    }

    async Task IAcpTurnRunner.SendFollowupAsync(string acpSessionId, string text, CancellationToken ct)
    {
        // Best-effort steer/enqueue: send a fresh prompt without owning turn completion.
        var promptParams = new JsonObject
        {
            ["sessionId"] = acpSessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        };
        try
        {
            await _connection.NotifyAsync("session/prompt", promptParams, ct).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "ACP follow-up send failed for session {SessionId}.", acpSessionId);
        }
    }

    Task IAcpTurnRunner.CancelAsync(string acpSessionId, CancellationToken ct) => SafeCancelAsync(acpSessionId);

    private async Task SafeCancelAsync(string acpSessionId)
    {
        try
        {
            await _connection.NotifyAsync(
                "session/cancel",
                new JsonObject { ["sessionId"] = acpSessionId },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "ACP cancel notify failed for session {SessionId}.", acpSessionId);
        }
    }

    private async Task EnsureInitializedAsync(CancellationToken ct)
    {
        if (_initialized)
        {
            return;
        }

        await _initLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            await _connection.RequestAsync(
                "initialize",
                new JsonObject
                {
                    ["protocolVersion"] = ProtocolVersion,
                    ["clientCapabilities"] = new JsonObject(),
                },
                ct).ConfigureAwait(false);

            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private void HandleNotification(string method, JsonObject parameters)
    {
        if (!string.Equals(method, "session/update", StringComparison.Ordinal))
        {
            return;
        }

        var sessionId = parameters["sessionId"]?.GetValue<string>();
        if (sessionId is null || parameters["update"] is not JsonObject update)
        {
            return;
        }

        var kind = update["sessionUpdate"]?.GetValue<string>();
        switch (kind)
        {
            case "agent_message_chunk":
                HandleAgentMessageChunk(sessionId, update);
                break;
            case "agent_thought_chunk":
                HandleReasoningChunk(sessionId, update);
                break;
            case "tool_call":
            case "tool_call_update":
                HandleToolCall(sessionId, update);
                break;
            case "plan":
                HandlePlan(sessionId, update);
                break;
            default:
                // usage_update / available_commands_update etc. are handled elsewhere (telemetry).
                break;
        }
    }

    private void HandleAgentMessageChunk(string sessionId, JsonObject update)
    {
        var text = (update["content"] as JsonObject)?["text"]?.GetValue<string>();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (_collectors.TryGetValue(sessionId, out var collector))
        {
            collector.Append(text);
        }

        if (_deltaSinks.TryGetValue(sessionId, out var sink))
        {
            try { sink(text); } catch (Exception ex) { _logger.LogDebug(ex, "Delta sink threw."); }
        }
    }

    private void HandleReasoningChunk(string sessionId, JsonObject update)
    {
        var text = (update["content"] as JsonObject)?["text"]?.GetValue<string>();
        if (string.IsNullOrEmpty(text) || !_progressContexts.TryGetValue(sessionId, out var ctx))
        {
            return;
        }

        // Coalesce reasoning tokens and flush on a newline or length threshold to bound writes.
        ctx.Reasoning.Append(text);
        if (text.Contains('\n', StringComparison.Ordinal) || ctx.Reasoning.Length >= ReasoningFlushChars)
        {
            FlushReasoning(sessionId);
        }
    }

    private void FlushReasoning(string sessionId)
    {
        if (!_progressContexts.TryGetValue(sessionId, out var ctx) || ctx.Reasoning.Length == 0)
        {
            return;
        }

        var text = ctx.Reasoning.ToString().Trim();
        ctx.Reasoning.Clear();
        if (text.Length > 0)
        {
            EmitProgress(_progress.ReasoningAsync(ctx.ConversationId, ctx.TurnId, text, CancellationToken.None));
        }
    }

    private void HandleToolCall(string sessionId, JsonObject update)
    {
        if (!_progressContexts.TryGetValue(sessionId, out var ctx))
        {
            return;
        }

        var toolCallId = update["toolCallId"]?.GetValue<string>();

        // Prefer a human-readable label; ACP puts it on the initial tool_call. Cache it by call id so
        // a later tool_call_update (which typically carries only id + status) keeps the proper name
        // instead of degrading to the opaque call id (e.g. "toolu_bdrk_…").
        var label = update["title"]?.GetValue<string>() ?? update["kind"]?.GetValue<string>();
        if (toolCallId is { Length: > 0 } id && label is { Length: > 0 })
        {
            ctx.ToolTitles[id] = label;
        }

        var toolName = label
            ?? (toolCallId is { Length: > 0 } known && ctx.ToolTitles.TryGetValue(known, out var cached) ? cached : null)
            ?? toolCallId
            ?? "tool";

        var status = update["status"]?.GetValue<string>();
        var phase = status switch
        {
            "completed" => "finished",
            "failed" => "failed",
            _ => "started",
        };

        EmitProgress(_progress.ToolAsync(ctx.ConversationId, ctx.TurnId, toolName, phase, mutating: false, CancellationToken.None));
    }

    private void HandlePlan(string sessionId, JsonObject update)
    {
        if (!_progressContexts.TryGetValue(sessionId, out var ctx))
        {
            return;
        }

        // ACP resends the whole plan on each update; collapse entries to text and skip duplicates.
        string text;
        if (update["entries"] is JsonArray entries)
        {
            var parts = entries
                .OfType<JsonObject>()
                .Select(e => e["content"]?.GetValue<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s));
            text = string.Join(" \u2192 ", parts);
        }
        else
        {
            text = update["content"]?.GetValue<string>() ?? "";
        }

        if (string.IsNullOrWhiteSpace(text) || string.Equals(text, ctx.LastPlan, StringComparison.Ordinal))
        {
            return;
        }

        ctx.LastPlan = text;
        EmitProgress(_progress.PlanAsync(ctx.ConversationId, ctx.TurnId, text, CancellationToken.None));
    }

    /// <summary>Fire-and-forget a progress write; ordering is preserved by the event's Seq (§13.2).</summary>
    private void EmitProgress(Task publish)
    {
        _ = publish.ContinueWith(
            t => _logger.LogDebug(t.Exception, "Progress publish failed."),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private Task<JsonNode?> HandleRequestAsync(string method, JsonObject parameters, CancellationToken ct)
    {
        if (!string.Equals(method, "session/request_permission", StringComparison.Ordinal))
        {
            throw new AcpRpcException(-32601, $"Unsupported client method '{method}'.");
        }

        // Local adapter: auto-approve when allow-all is configured (the durable high-impact approval
        // path, spec §8.4, is enforced out-of-session and is not modeled by this local adapter).
        if (_options.AllowAllTools && parameters["options"] is JsonArray options)
        {
            foreach (var option in options.OfType<JsonObject>())
            {
                var optionKind = option["kind"]?.GetValue<string>();
                if (optionKind is "allow_once" or "allow_always")
                {
                    return Task.FromResult<JsonNode?>(new JsonObject
                    {
                        ["outcome"] = new JsonObject
                        {
                            ["outcome"] = "selected",
                            ["optionId"] = option["optionId"]?.GetValue<string>(),
                        },
                    });
                }
            }
        }

        return Task.FromResult<JsonNode?>(new JsonObject
        {
            ["outcome"] = new JsonObject { ["outcome"] = "cancelled" },
        });
    }

    private static Exception MapError(AcpRpcException ex)
    {
        var message = ex.Message;
        if (message.Contains("401", StringComparison.OrdinalIgnoreCase)
            || message.Contains("unauthor", StringComparison.OrdinalIgnoreCase)
            || message.Contains("authenticate", StringComparison.OrdinalIgnoreCase)
            || message.Contains("login", StringComparison.OrdinalIgnoreCase))
        {
            return new CopilotAuthException(message, ex);
        }

        if (message.Contains("rate limit", StringComparison.OrdinalIgnoreCase)
            || message.Contains("rate_limit", StringComparison.OrdinalIgnoreCase)
            || message.Contains("429", StringComparison.Ordinal))
        {
            return new RateLimitedException(message, ex);
        }

        return ex;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _initLock.Dispose();
        return _connection.DisposeAsync();
    }
}

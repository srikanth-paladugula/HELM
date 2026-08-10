using DurableAgent.Contracts;
using DurableAgent.Shared.Cosmos;
using DurableAgent.Shared.Payloads;
using DurableAgent.Shared.Tokens;
using DurableAgent.Worker.Activities;
using DurableAgent.Worker.Copilot;
using DurableAgent.Worker.Entities;

namespace DurableAgent.Worker.Tests.Activities;

/// <summary>An in-memory <see cref="IIdempotencyGate"/> for tests.</summary>
internal sealed class FakeIdempotencyGate : IIdempotencyGate
{
    private readonly Dictionary<string, PayloadRef> _done = new(StringComparer.Ordinal);

    public List<string> Begun { get; } = [];

    public Task<IdempotencyResult> TryBeginAsync(string idempotencyKey, CancellationToken ct)
    {
        if (_done.TryGetValue(idempotencyKey, out var stored))
        {
            return Task.FromResult(new IdempotencyResult(IdempotencyStatus.AlreadyDone, stored));
        }

        Begun.Add(idempotencyKey);
        return Task.FromResult(new IdempotencyResult(IdempotencyStatus.Started, null));
    }

    public Task CompleteAsync(string idempotencyKey, PayloadRef result, CancellationToken ct)
    {
        _done[idempotencyKey] = result;
        return Task.CompletedTask;
    }

    public void Seed(string key, PayloadRef result) => _done[key] = result;
}

/// <summary>An inline-only <see cref="IPayloadStore"/> for tests.</summary>
internal sealed class FakePayloadStore : IPayloadStore
{
    public Task<PayloadRef> PackAsync(string content, string contentType, CancellationToken ct) =>
        Task.FromResult(new PayloadRef { Kind = PayloadKind.Inline, Inline = content, ContentType = contentType, SizeBytes = content.Length, Sha256 = "x" });

    public Task<string> UnpackAsync(PayloadRef pref, CancellationToken ct) =>
        Task.FromResult(pref.Inline ?? string.Empty);
}

/// <summary>A fixed-token <see cref="ITokenBroker"/> for tests.</summary>
internal sealed class FakeTokenBroker : ITokenBroker
{
    public Task<string> GetUsableTokenAsync(string oid, CancellationToken ct) => Task.FromResult("tok");
}

/// <summary>A counting <see cref="IGitHubTokenRefresher"/> for tests.</summary>
internal sealed class FakeRefresher : IGitHubTokenRefresher
{
    public int Calls { get; private set; }

    public Task<string> RefreshAsync(string oid, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult("tok-refreshed");
    }
}

/// <summary>A single-profile <see cref="IProfileProvider"/> for tests.</summary>
internal sealed class FakeProfileProvider : IProfileProvider
{
    private readonly AgentProfile _base = new(
        "base", "Base agent", "You are base.", ["graph.readMail"], [], null, false, "gpt-4.1", FactExtractionMode.Inline);

    public AgentProfile GetProfile(string persona) => _base;

    public IReadOnlyList<AgentProfile> All => [_base];
}

/// <summary>A no-op <see cref="IStreamPublisher"/> for tests.</summary>
internal sealed class FakeStreamPublisher : IStreamPublisher
{
    public int IdleCount { get; private set; }

    public Task PublishDeltaAsync(string conversationId, string delta, CancellationToken ct) => Task.CompletedTask;

    public Task PublishIdleAsync(string conversationId, CancellationToken ct)
    {
        IdleCount++;
        return Task.CompletedTask;
    }
}

/// <summary>A capturing <see cref="IProgressPublisher"/> for tests.</summary>
internal sealed class FakeProgressPublisher : IProgressPublisher
{
    public List<string> Milestones { get; } = [];
    public List<string> Tools { get; } = [];

    public Task ReasoningAsync(string conversationId, string turnId, string text, CancellationToken ct) => Task.CompletedTask;

    public Task ToolAsync(string conversationId, string turnId, string toolName, string phase, bool mutating, CancellationToken ct)
    {
        Tools.Add($"{toolName}:{phase}");
        return Task.CompletedTask;
    }

    public Task PlanAsync(string conversationId, string turnId, string text, CancellationToken ct) => Task.CompletedTask;

    public Task MilestoneAsync(string conversationId, string turnId, string label, CancellationToken ct)
    {
        Milestones.Add(label);
        return Task.CompletedTask;
    }
}

/// <summary>A capturing <see cref="ITelemetryEmitter"/> for tests.</summary>
internal sealed class FakeTelemetryEmitter : ITelemetryEmitter
{
    public List<TurnTelemetry> Emitted { get; } = [];

    public Task EmitAsync(TurnTelemetry telemetry, CancellationToken ct)
    {
        Emitted.Add(telemetry);
        return Task.CompletedTask;
    }
}

/// <summary>A configurable fake session.</summary>
internal sealed class FakeSession : ICopilotSession
{
    public string SessionId { get; init; } = "agent-x";
    public string WorkspacePath { get; init; } = "/ws";
    public bool IsNew { get; init; }
    public int SendCount { get; private set; }
    public string? LastPrompt { get; private set; }
    public int AuthFailuresRemaining { get; set; }
    public int RateLimitFailuresRemaining { get; set; }
    public Func<string, string> OnSend { get; init; } = _ => TestEnvelopes.Valid;

    public Task<string> SendAndWaitAsync(string prompt, CancellationToken ct)
    {
        SendCount++;
        LastPrompt = prompt;
        if (RateLimitFailuresRemaining > 0)
        {
            RateLimitFailuresRemaining--;
            throw new RateLimitedException();
        }

        if (AuthFailuresRemaining > 0)
        {
            AuthFailuresRemaining--;
            throw new CopilotAuthException();
        }

        return Task.FromResult(OnSend(prompt));
    }

    public Task SendAsync(string message, MessageMode mode, CancellationToken ct) => Task.CompletedTask;

    public Task AbortAsync(string reason, CancellationToken ct) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A fake client with configurable resume/create behavior.</summary>
internal sealed class FakeClient : ICopilotClient
{
    public FakeSession? ResumeResult { get; set; }
    public Queue<FakeSession> CreateQueue { get; } = new();
    public int CreateCount { get; private set; }
    public SessionConfig? LastConfig { get; private set; }

    public Task<ICopilotSession> ResumeSessionAsync(string sessionId, CancellationToken ct) =>
        ResumeResult is null
            ? throw new InvalidOperationException("session miss")
            : Task.FromResult<ICopilotSession>(ResumeResult);

    public Task<ICopilotSession> CreateSessionAsync(SessionConfig config, CancellationToken ct)
    {
        CreateCount++;
        LastConfig = config;
        return Task.FromResult<ICopilotSession>(CreateQueue.Dequeue());
    }

    public Task<CopilotStatus> GetStatusAsync(CancellationToken ct) => Task.FromResult(new CopilotStatus(true, null));

    public Task<IReadOnlyList<string>> ListSessionsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task DeleteSessionAsync(string sessionId, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>A factory returning a fixed fake client.</summary>
internal sealed class FakeClientFactory : ICopilotClientFactory
{
    private readonly ICopilotClient _client;

    public FakeClientFactory(ICopilotClient client) => _client = client;

    public ICopilotClient GetClient(string conversationId) => _client;
}

/// <summary>Canned turn envelopes for tests.</summary>
internal static class TestEnvelopes
{
    public const string Valid = """
    { "assistant": "Done.", "directives": { "terminal": false }, "facts": [], "checkpointSummary": "s" }
    """;
}

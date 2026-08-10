using DurableAgent.Contracts;
using DurableAgent.Shared.Approvals;
using DurableAgent.Shared.Cosmos;
using DurableAgent.Shared.Payloads;
using DurableAgent.Shared.Tokens;
using DurableAgent.Worker.Activities;
using DurableAgent.Worker.Copilot;
using DurableAgent.Worker.Entities;
using DurableAgent.Worker.Orchestrators;
using DurableAgent.Worker.Tests.Activities;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Client;
using Microsoft.DurableTask.Client.AzureManaged;
using Microsoft.DurableTask.Worker;
using Microsoft.DurableTask.Worker.AzureManaged;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DurableAgent.Worker.Tests.E2E;

/// <summary>
/// End-to-end integration tests (spec §21.7) that run the real orchestrator, entities, and
/// activities against the <b>Durable Task Scheduler emulator</b> (local Docker,
/// <c>mcr.microsoft.com/dts/dts-emulator</c>). Only the Copilot/tool seams are test doubles; the
/// durable machinery — external-event delivery, entity state, activity dispatch, and the durable
/// approval loop — is exercised for real. Assertions are made on durable side effects (persisted
/// transcript, executed approved tool) which prove the full path deterministically. Skipped
/// automatically when the emulator is unreachable.
/// </summary>
public sealed class EmulatorE2ETests
{
    private const string ConnectionString = "Endpoint=http://localhost:8080;Authentication=None;TaskHub=default";
    private const string SkipReason =
        "DTS emulator not reachable on localhost:8080. Run: docker run -d -p 8080:8080 -p 8082:8082 mcr.microsoft.com/dts/dts-emulator:latest";

    private const string ContinueEnvelope = """
    { "assistant": "Here is what I found.", "directives": { "terminal": false }, "facts": [], "checkpointSummary": "s" }
    """;

    private const string ApprovalEnvelope = """
    {
      "assistant": "I need approval to send that mail.",
      "directives": {
        "needsApproval": true,
        "approval": { "action": "graph.sendMail", "summary": "Send the incident summary email", "approverOid": "approver-oid", "slaHours": 1 },
        "terminal": false
      },
      "facts": [],
      "checkpointSummary": "s"
    }
    """;

    [SkippableFact]
    public async Task MultiTurn_AgainstEmulator_DeliversEventsAndPersistsTranscript()
    {
        Skip.IfNot(await EmulatorReachableAsync(), SkipReason);

        var transcript = new InMemoryTranscriptStore();
        var tools = new RecordingToolInvoker();
        var approvals = new CapturingApprovalSender();
        var copilot = new ScriptedCopilotFactory(_ => ContinueEnvelope);
        using var host = BuildHost(copilot, tools, transcript, approvals);
        await host.StartAsync();
        try
        {
            var client = host.Services.GetRequiredService<DurableTaskClient>();
            var convId = $"conv-e2e-{Guid.NewGuid():N}";
            var input = new AgentInput(convId, "owner-oid", OrchestratorVersions.Current);

            await client.ScheduleNewOrchestrationInstanceAsync(nameof(AgentOrchestrator_v1), input, new StartOrchestrationOptions(convId));
            await WaitForRunningAsync(client, convId);

            // Two distinct turns exercise the loop, per-turn entity indexing, and repeated dispatch.
            await client.RaiseEventAsync(convId, EventNames.UserMessage, new UserMessage("summarize open incidents", "cm-1", DateTimeOffset.UtcNow));
            await WaitForAsync(() => transcript.Count >= 2, "first turn transcript");

            await client.RaiseEventAsync(convId, EventNames.UserMessage, new UserMessage("now the sev-1s only", "cm-2", DateTimeOffset.UtcNow));
            await WaitForAsync(() => transcript.Count >= 4, "second turn transcript");

            Assert.Equal(4, transcript.Count); // 2 turns × (user + assistant)
        }
        finally
        {
            await StopAsync(host);
        }
    }

    [SkippableFact]
    public async Task DurableApproval_AgainstEmulator_CaptureWaitExecute()
    {
        Skip.IfNot(await EmulatorReachableAsync(), SkipReason);

        var transcript = new InMemoryTranscriptStore();
        var tools = new RecordingToolInvoker();
        var approvals = new CapturingApprovalSender();
        var copilot = new ScriptedCopilotFactory(call => call == 1 ? ApprovalEnvelope : ContinueEnvelope);
        using var host = BuildHost(copilot, tools, transcript, approvals);
        await host.StartAsync();
        try
        {
            var client = host.Services.GetRequiredService<DurableTaskClient>();
            var convId = $"conv-e2e-{Guid.NewGuid():N}";
            var input = new AgentInput(convId, "owner-oid", OrchestratorVersions.Current);

            await client.ScheduleNewOrchestrationInstanceAsync(nameof(AgentOrchestrator_v1), input, new StartOrchestrationOptions(convId));
            await WaitForRunningAsync(client, convId);
            await client.RaiseEventAsync(convId, EventNames.UserMessage, new UserMessage("email the exec the summary", "cm-1", DateTimeOffset.UtcNow));

            // The orchestrator captures the tool call, assigns a replay-stable approvalId, and notifies
            // the approver — we recover that id from the notification activity (no dashboard needed).
            var approvalId = await approvals.WaitForApprovalIdAsync(TimeSpan.FromSeconds(60));
            Assert.StartsWith("appr-", approvalId, StringComparison.Ordinal);

            await client.RaiseEventAsync(convId, EventNames.ApprovalPrefix + approvalId,
                new ApprovalDecision(Approved: true, By: "approver-oid", Comment: null, DecidedAt: DateTimeOffset.UtcNow));

            // After approval, the high-impact tool is executed out-of-session via IToolInvoker.
            await WaitForAsync(() => tools.Invoked.Contains("graph.sendMail"), "approved tool execution");

            Assert.Contains("graph.sendMail", tools.Invoked);
        }
        finally
        {
            await StopAsync(host);
        }
    }

    private static async Task WaitForAsync(Func<bool> condition, string what)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (!condition())
        {
            if (cts.IsCancellationRequested)
            {
                throw new TimeoutException($"Timed out waiting for: {what}.");
            }

            await Task.Delay(200, cts.Token);
        }
    }

    private static async Task WaitForRunningAsync(DurableTaskClient client, string convId)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!cts.IsCancellationRequested)
        {
            var meta = await client.GetInstanceAsync(convId, getInputsAndOutputs: false, cts.Token);
            if (meta is not null && meta.RuntimeStatus is OrchestrationRuntimeStatus.Running or OrchestrationRuntimeStatus.Completed)
            {
                return;
            }

            await Task.Delay(200, cts.Token);
        }

        throw new TimeoutException("Orchestration instance never reached the Running state.");
    }

    private static async Task StopAsync(IHost host)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await host.StopAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Best-effort shutdown.
        }
    }

    private static async Task<bool> EmulatorReachableAsync()
    {
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await tcp.ConnectAsync("localhost", 8080, cts.Token);
            return tcp.Connected;
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
    }

    private static IHost BuildHost(ScriptedCopilotFactory copilot, RecordingToolInvoker tools, InMemoryTranscriptStore transcript, CapturingApprovalSender approvals)
    {
        var builder = Host.CreateApplicationBuilder();
        var s = builder.Services;

        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        // Activity implementations.
        s.AddTransient<RunAgentTurn>();
        s.AddTransient<PersistTranscript>();
        s.AddTransient<NotifyApprover>();
        s.AddTransient<ExecuteApprovedAction>();

        // Seams — test doubles (the durable machinery below is real).
        s.AddSingleton<IIdempotencyGate, FakeIdempotencyGate>();
        s.AddSingleton<ITokenBroker, FakeTokenBroker>();
        s.AddSingleton<IGitHubTokenRefresher, FakeRefresher>();
        s.AddSingleton<IPayloadStore, FakePayloadStore>();
        s.AddSingleton<ICopilotClientFactory>(copilot);
        s.AddSingleton<IProfileProvider, FakeProfileProvider>();
        s.AddSingleton<IStreamPublisher, FakeStreamPublisher>();
        s.AddSingleton<IProgressPublisher, FakeProgressPublisher>();
        s.AddSingleton<IControlChannelSubscriber, NullControlChannelSubscriber>();
        s.AddSingleton<ITelemetryEmitter, FakeTelemetryEmitter>();
        s.AddSingleton<IToolSchemaValidator, AllowAllToolSchemaValidator>();
        s.AddSingleton<ITranscriptStore>(transcript);
        s.AddSingleton<IConversationStore, InMemoryConversationStore>();
        s.AddSingleton<IMessageDeduplicationStore, InMemoryMessageDeduplicationStore>();
        s.AddSingleton(TimeProvider.System);
        s.AddSingleton<IApprovalTokenIssuer, FakeApprovalTokenIssuer>();
        s.AddSingleton<IApprovalNotificationSender>(approvals);
        s.AddSingleton<IToolInvoker>(tools);

        // Real Durable Task worker + client against the emulator.
        s.AddDurableTaskWorker(worker =>
        {
            worker.AddTasks(registry =>
            {
                registry.AddOrchestrator<AgentOrchestrator_v1>();
                registry.AddActivity<RunAgentTurnActivity>();
                registry.AddActivity<PersistTranscriptActivity>();
                registry.AddActivity<NotifyApproverActivity>();
                registry.AddActivity<ExecuteApprovedActionActivity>();
                registry.AddEntity<ConversationStateEntity>();
                registry.AddEntity<TokenLeaseEntity>();
                registry.AddEntity<IdempotencyEntity>();
                registry.AddEntity<ApprovalRegistryEntity>();
            });
            worker.UseDurableTaskScheduler(ConnectionString);
        });
        s.AddDurableTaskClient(client => client.UseDurableTaskScheduler(ConnectionString));

        return builder.Build();
    }
}

/// <summary>A scripted Copilot factory whose session returns an envelope chosen per send-count.</summary>
internal sealed class ScriptedCopilotFactory : ICopilotClientFactory
{
    private readonly ScriptedCopilotClient _client;

    public ScriptedCopilotFactory(Func<int, string> envelopeForCall) => _client = new ScriptedCopilotClient(envelopeForCall);

    public ICopilotClient GetClient(string conversationId) => _client;
}

/// <summary>A Copilot client whose sessions always create fresh and return scripted envelopes.</summary>
internal sealed class ScriptedCopilotClient : ICopilotClient
{
    private readonly Func<int, string> _envelopeForCall;
    private int _calls;

    public ScriptedCopilotClient(Func<int, string> envelopeForCall) => _envelopeForCall = envelopeForCall;

    public Task<ICopilotSession> ResumeSessionAsync(string sessionId, CancellationToken ct) =>
        throw new InvalidOperationException("session miss");

    public Task<ICopilotSession> CreateSessionAsync(SessionConfig config, CancellationToken ct) =>
        Task.FromResult<ICopilotSession>(new ScriptedCopilotSession(config.SessionId, () => _envelopeForCall(Interlocked.Increment(ref _calls))));

    public Task<CopilotStatus> GetStatusAsync(CancellationToken ct) => Task.FromResult(new CopilotStatus(true, null));

    public Task<IReadOnlyList<string>> ListSessionsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);

    public Task DeleteSessionAsync(string sessionId, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>A fresh session that returns a scripted envelope from <c>SendAndWaitAsync</c>.</summary>
internal sealed class ScriptedCopilotSession : ICopilotSession
{
    private readonly Func<string> _envelope;

    public ScriptedCopilotSession(string sessionId, Func<string> envelope)
    {
        SessionId = sessionId;
        _envelope = envelope;
    }

    public string SessionId { get; }

    public string WorkspacePath => "/ws";

    public bool IsNew => true;

    public Task<string> SendAndWaitAsync(string prompt, CancellationToken ct) => Task.FromResult(_envelope());

    public Task SendAsync(string message, MessageMode mode, CancellationToken ct) => Task.CompletedTask;

    public Task AbortAsync(string reason, CancellationToken ct) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Records out-of-session tool invocations from the approved-action path.</summary>
internal sealed class RecordingToolInvoker : IToolInvoker
{
    private readonly System.Collections.Concurrent.ConcurrentBag<string> _invoked = [];

    public IReadOnlyCollection<string> Invoked => _invoked;

    public Task<PayloadRef> InvokeAsync(string toolName, object args, string idempotencyKey, CancellationToken ct)
    {
        _invoked.Add(toolName);
        return Task.FromResult(new PayloadRef { Kind = PayloadKind.Inline, Inline = "{\"ok\":true}", ContentType = "application/json", SizeBytes = 11, Sha256 = "x" });
    }
}

/// <summary>A no-op approval token issuer.</summary>
internal sealed class FakeApprovalTokenIssuer : IApprovalTokenIssuer
{
    public Task<string> IssueAsync(string conversationId, ApprovalRequest request, CancellationToken ct) =>
        Task.FromResult("approval-token");

    public Task<ApprovalTokenClaims?> VerifyAsync(string token, CancellationToken ct) =>
        Task.FromResult<ApprovalTokenClaims?>(null);
}

/// <summary>Captures the orchestrator-assigned <c>ApprovalId</c> from the notification activity.</summary>
internal sealed class CapturingApprovalSender : IApprovalNotificationSender
{
    private readonly TaskCompletionSource<string> _approvalId = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task SendAsync(string conversationId, ApprovalRequest request, string approvalToken, CancellationToken ct)
    {
        _approvalId.TrySetResult(request.ApprovalId);
        return Task.CompletedTask;
    }

    public async Task<string> WaitForApprovalIdAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var completed = await Task.WhenAny(_approvalId.Task, Task.Delay(Timeout.Infinite, cts.Token));
        if (completed != _approvalId.Task)
        {
            throw new TimeoutException("Approver was never notified (no ApprovalId captured).");
        }

        return await _approvalId.Task;
    }
}

/// <summary>An in-memory transcript store that counts appended messages.</summary>
internal sealed class InMemoryTranscriptStore : ITranscriptStore
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public Task AppendAsync(MessageRecord message, CancellationToken ct)
    {
        Interlocked.Increment(ref _count);
        return Task.CompletedTask;
    }

    public Task<DurableAgent.Contracts.Page<MessageRecord>> ReadAsync(string conversationId, string? cursor, int limit, CancellationToken ct) =>
        Task.FromResult(new DurableAgent.Contracts.Page<MessageRecord>([], null));

    public Task DeleteConversationAsync(string conversationId, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>An in-memory conversation store.</summary>
internal sealed class InMemoryConversationStore : IConversationStore
{
    private readonly Dictionary<string, ConversationSummary> _store = new(StringComparer.Ordinal);

    public Task UpsertAsync(ConversationSummary conversation, CancellationToken ct)
    {
        lock (_store)
        {
            _store[conversation.ConversationId] = conversation;
        }

        return Task.CompletedTask;
    }

    public Task<ConversationSummary?> GetAsync(string ownerOid, string conversationId, CancellationToken ct)
    {
        lock (_store)
        {
            return Task.FromResult(_store.TryGetValue(conversationId, out var c) ? c : null);
        }
    }

    public Task<DurableAgent.Contracts.Page<ConversationSummary>> ListAsync(string ownerOid, string? cursor, int limit, CancellationToken ct) =>
        Task.FromResult(new DurableAgent.Contracts.Page<ConversationSummary>([], null));

    public Task DeleteAsync(string ownerOid, string conversationId, CancellationToken ct) => Task.CompletedTask;

    public Task<ConversationSummary?> GetByIdAsync(string conversationId, CancellationToken ct)
    {
        lock (_store)
        {
            return Task.FromResult(_store.TryGetValue(conversationId, out var c) ? c : null);
        }
    }
}

/// <summary>In-memory overflow dedupe store used by emulator E2E tests.</summary>
internal sealed class InMemoryMessageDeduplicationStore : IMessageDeduplicationStore
{
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public Task<bool> IsDuplicateAsync(string conversationId, string clientMsgId, TimeSpan ttl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(conversationId);
        ArgumentNullException.ThrowIfNull(clientMsgId);

        var key = $"{conversationId}:{clientMsgId}";
        lock (_gate)
        {
            if (!_seen.Add(key))
            {
                return Task.FromResult(true);
            }
        }

        return Task.FromResult(false);
    }
}

/// <summary>No-op control channel subscriber for emulator E2E tests.</summary>
internal sealed class NullControlChannelSubscriber : IControlChannelSubscriber
{
    public async IAsyncEnumerable<ControlMessage> SubscribeAsync(string conversationId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        yield break;
    }
}

/// <summary>Permissive schema validator for emulator E2E tests.</summary>
internal sealed class AllowAllToolSchemaValidator : IToolSchemaValidator
{
    public string? Validate(string toolName, object args) => null;
}

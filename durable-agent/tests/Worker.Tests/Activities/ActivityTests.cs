using System.Text.Json;
using DurableAgent.Contracts;
using DurableAgent.Shared.Tokens;
using DurableAgent.Worker.Activities;
using DurableAgent.Worker.Copilot;
using Microsoft.Extensions.Logging.Abstractions;

namespace DurableAgent.Worker.Tests.Activities;

/// <summary>Tests for the activities (spec §21.3, §21.5 — Phase 5 verify).</summary>
public sealed class ActivityTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static TurnRequest Request(FakePayloadStore payloads, string digestJson, string prompt) =>
        new(
            Oid: "oid-1",
            ConversationId: "conv-1",
            TurnId: "turn-conv-1-1",
            Persona: "base",
            Prompt: new PayloadRef { Kind = PayloadKind.Inline, Inline = prompt },
            MemoryDigest: new PayloadRef { Kind = PayloadKind.Inline, Inline = digestJson },
            IdempotencyKey: "ik-turn-conv-1-1-run");

    private static RunAgentTurn Sut(
        FakeIdempotencyGate gate, FakePayloadStore payloads, FakeClient client, FakeRefresher refresher) =>
        new(gate, new FakeTokenBroker(), refresher, payloads, new FakeClientFactory(client),
            new FakeProfileProvider(), new FakeStreamPublisher(), new FakeProgressPublisher(), new FakeTelemetryEmitter(),
            new NullControlChannelSubscriber(),
            NullLogger<RunAgentTurn>.Instance);

    [Fact]
    public async Task RunAgentTurn_AlreadyDone_ReturnsStoredResult_WithoutCallingCopilot()
    {
        var gate = new FakeIdempotencyGate();
        var payloads = new FakePayloadStore();
        var client = new FakeClient();
        var refresher = new FakeRefresher();

        var stored = new TurnResult(
            new PayloadRef { Kind = PayloadKind.Inline, Inline = "cached reply" }, "cached",
            false, null, null, null, null, true, [], null, null, "sum");
        gate.Seed("ik-turn-conv-1-1-run", new PayloadRef { Kind = PayloadKind.Inline, Inline = JsonSerializer.Serialize(stored, Web) });

        var result = await Sut(gate, payloads, client, refresher).ExecuteAsync(Request(payloads, "", "hi"), CancellationToken.None);

        Assert.True(result.Terminal);
        Assert.Equal("cached", result.Summary);
        Assert.Equal(0, client.CreateCount);
    }

    [Fact]
    public async Task RunAgentTurn_SessionMiss_CreatesAndPrimesWithFactsAndRecentTurns()
    {
        var gate = new FakeIdempotencyGate();
        var payloads = new FakePayloadStore();
        var created = new FakeSession { IsNew = true };
        var client = new FakeClient { ResumeResult = null };
        client.CreateQueue.Enqueue(created);
        var refresher = new FakeRefresher();

        var digest = new ConversationDigest(
            new CheckpointMirror("ckpt", "T", "the summary", DateTimeOffset.UtcNow),
            [new MemoryFact("entity", "service", "Payments")],
            [new TurnRecord("turn-0", 0, "earlier", "reply", DateTimeOffset.UtcNow, [])]);

        await Sut(gate, payloads, client, refresher)
            .ExecuteAsync(Request(payloads, JsonSerializer.Serialize(digest, Web), "next"), CancellationToken.None);

        Assert.Equal(1, client.CreateCount);
        Assert.NotNull(created.LastPrompt);
        Assert.Contains("[Facts]", created.LastPrompt!, StringComparison.Ordinal);
        Assert.Contains("[Recent]", created.LastPrompt!, StringComparison.Ordinal);
        Assert.Contains("next", created.LastPrompt!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAgentTurn_On401_RefreshesOnceAndRetries()
    {
        var gate = new FakeIdempotencyGate();
        var payloads = new FakePayloadStore();
        var resumed = new FakeSession { IsNew = false, AuthFailuresRemaining = 1 };
        var retry = new FakeSession { IsNew = true };
        var client = new FakeClient { ResumeResult = resumed };
        client.CreateQueue.Enqueue(retry);
        var refresher = new FakeRefresher();

        var result = await Sut(gate, payloads, client, refresher)
            .ExecuteAsync(Request(payloads, "", "hi"), CancellationToken.None);

        Assert.Equal(1, refresher.Calls);
        Assert.Equal(1, retry.SendCount);
        Assert.False(result.Terminal);
    }

    [Fact]
    public async Task RunAgentTurn_SecondConsecutive401_ThrowsReLinkRequired()
    {
        var gate = new FakeIdempotencyGate();
        var payloads = new FakePayloadStore();
        var resumed = new FakeSession { IsNew = false, AuthFailuresRemaining = 1 };
        var retry = new FakeSession { IsNew = true, AuthFailuresRemaining = 1 };
        var client = new FakeClient { ResumeResult = resumed };
        client.CreateQueue.Enqueue(retry);
        var refresher = new FakeRefresher();

        await Assert.ThrowsAsync<ReLinkRequiredException>(() =>
            Sut(gate, payloads, client, refresher).ExecuteAsync(Request(payloads, "", "hi"), CancellationToken.None));

        Assert.Equal(1, refresher.Calls);
    }

    [Fact]
    public async Task RunAgentTurn_OnRateLimit_BacksOffAndRetries()
    {
        var gate = new FakeIdempotencyGate();
        var payloads = new FakePayloadStore();
        var resumed = new FakeSession { IsNew = false, RateLimitFailuresRemaining = 2 };
        var client = new FakeClient { ResumeResult = resumed };
        var refresher = new FakeRefresher();

        var result = await Sut(gate, payloads, client, refresher)
            .ExecuteAsync(Request(payloads, "", "hi"), CancellationToken.None);

        Assert.Equal(3, resumed.SendCount); // 2 rate-limited + 1 success
        Assert.False(result.Terminal);
    }

    [Fact]
    public async Task ExecuteApprovedAction_IsIdempotent()
    {
        var gate = new FakeIdempotencyGate();
        var invoker = new CountingToolInvoker();
        var sut = new ExecuteApprovedAction(gate, invoker, new NullToolSchemaValidator());
        var args = new ExecuteApprovedArgs("graph.sendMail", new { to = "x" }, "ik-appr-1");

        var first = await sut.ExecuteAsync(args, CancellationToken.None);
        var second = await sut.ExecuteAsync(args, CancellationToken.None);

        Assert.Equal(1, invoker.Calls);
        Assert.Equal(first.Inline, second.Inline);
    }

    [Fact]
    public void CopilotTelemetryMapper_MapsEachToolCall()
    {
        ToolCallEvent[] events =
        [
            new("t1", "graph.listIncidents", "graph", false, null, 12, true, null),
            new("t2", "graph.draftMessage", "graph", true, "ik-1", 30, true, "https://audit/1"),
            new("t3", "graph.sendMail", "graph", true, "ik-2", 44, false, "https://audit/2"),
        ];

        var invocations = events.Select(CopilotTelemetryMapper.ToInvocation).ToList();

        Assert.Equal(3, invocations.Count);
        Assert.Equal("graph.draftMessage", invocations[1].ToolName);
        Assert.True(invocations[1].Mutating);
        Assert.Equal("https://audit/2", invocations[2].AuditBlobUri);
        Assert.False(invocations[2].Success);
    }

    private sealed class CountingToolInvoker : IToolInvoker
    {
        public int Calls { get; private set; }

        public Task<PayloadRef> InvokeAsync(string toolName, object args, string idempotencyKey, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new PayloadRef { Kind = PayloadKind.Inline, Inline = "tool-result", Sha256 = "y" });
        }
    }

    /// <summary>No-op control channel subscriber for tests (F5) — never receives messages.</summary>
    private sealed class NullControlChannelSubscriber : IControlChannelSubscriber
    {
        public async IAsyncEnumerable<ControlMessage> SubscribeAsync(string conversationId,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    /// <summary>Always-valid schema validator for tests (F2) — never rejects.</summary>
    private sealed class NullToolSchemaValidator : IToolSchemaValidator
    {
        public string? Validate(string toolName, object args) => null;
    }
}

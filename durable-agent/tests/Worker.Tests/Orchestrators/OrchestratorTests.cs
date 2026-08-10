using System.Text.Json;
using DurableAgent.Contracts;
using DurableAgent.Worker.Orchestrators;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Entities;

namespace DurableAgent.Worker.Tests.Orchestrators;

/// <summary>Tests for the orchestrator's deterministic helpers, versioning, and retry policies (spec §8, §21.2).</summary>
public sealed class OrchestratorTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly AgentInput Input = new("conv-abc", "oid-1", OrchestratorVersions.Current, "base");

    [Fact]
    public void StateId_UsesConversationStateEntityAndConversationId()
    {
        var id = Harness.State(Input);

        // Durable Task normalizes entity names to lower-case (case-insensitive).
        Assert.Equal(nameof(DurableAgent.Worker.Entities.ConversationStateEntity), id.Name, ignoreCase: true);
        Assert.Equal("conv-abc", id.Key);
    }

    [Fact]
    public void PackInline_ProducesInlinePayloadWithSha256()
    {
        var pref = Harness.Inline("hello world");

        Assert.Equal(PayloadKind.Inline, pref.Kind);
        Assert.Equal("hello world", pref.Inline);
        Assert.False(string.IsNullOrEmpty(pref.Sha256));
    }

    [Fact]
    public void PackInline_IsDeterministic()
    {
        var a = Harness.Inline("same");
        var b = Harness.Inline("same");

        Assert.Equal(a.Sha256, b.Sha256);
        Assert.Equal(a.SizeBytes, b.SizeBytes);
    }

    [Fact]
    public void PackDigest_RoundTripsThroughJson()
    {
        var digest = new ConversationDigest(
            new CheckpointMirror("ckpt", "T", "sum", DateTimeOffset.UnixEpoch),
            [new MemoryFact("entity", "service", "Payments")],
            []);

        var pref = Harness.Digest(digest);
        var back = JsonSerializer.Deserialize<ConversationDigest>(pref.Inline!, Web);

        Assert.NotNull(back);
        Assert.Equal("ckpt", back!.Checkpoint!.CheckpointId);
        Assert.Single(back.Facts);
    }

    [Fact]
    public void BuildTurnRequest_UsesReplayStableIdempotencyKey()
    {
        var req = Harness.Req(Input, "turn-conv-abc-3", "hi", new ConversationDigest(null, [], []));

        Assert.Equal("ik-turn-conv-abc-3-runturn", req.IdempotencyKey);
        Assert.Equal("oid-1", req.Oid);
        Assert.Equal("conv-abc", req.ConversationId);
        Assert.Equal("hi", req.Prompt.Inline);
    }

    [Fact]
    public void VersionPinning_ConcreteTypeNameMatchesCurrentVersion()
    {
        // An in-flight instance is dispatched by "AgentOrchestrator_" + pinned version (§8.1).
        Assert.Equal("AgentOrchestrator_" + OrchestratorVersions.Current, nameof(AgentOrchestrator_v1));
    }

    [Theory]
    [InlineData("copilot", 3)]
    [InlineData("readonly", 5)]
    [InlineData("mutating", 3)]
    [InlineData("notify", 5)]
    public void StdRetry_HasExpectedAttempts(string which, int expectedAttempts)
    {
        var options = which switch
        {
            "copilot" => StdRetry.Copilot,
            "readonly" => StdRetry.ReadOnly,
            "mutating" => StdRetry.Mutating,
            _ => StdRetry.Notify,
        };

        Assert.Equal(expectedAttempts, options.Retry!.Policy!.MaxNumberOfAttempts);
        Assert.Equal(2.0, options.Retry.Policy.BackoffCoefficient);
    }

    /// <summary>Exposes the protected deterministic helpers of <see cref="BaseOrchestrator"/> for tests.</summary>
    private sealed class Harness : BaseOrchestrator
    {
        public override Task<object?> RunAsync(TaskOrchestrationContext context, AgentInput input) =>
            Task.FromResult<object?>(null);

        public static EntityInstanceId State(AgentInput i) => StateId(i);

        public static PayloadRef Inline(string s) => PackInline(s);

        public static PayloadRef Digest(ConversationDigest d) => PackDigest(d);

        public static TurnRequest Req(AgentInput i, string turnId, string prompt, ConversationDigest d) =>
            BuildTurnRequest(i, turnId, prompt, d);
    }
}

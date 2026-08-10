using System.Text.Json;
using DurableAgent.Contracts;
using DurableAgent.Worker.Entities;

namespace DurableAgent.Worker.Tests.Entities;

/// <summary>Tests for the durable entities' state logic (spec §21.4).</summary>
public sealed class EntityTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void ConversationState_StaysWellUnder800Kb_AfterManyTurns()
    {
        var state = new ConversationState();

        // Simulate a long conversation. Turns are bounded; facts reuse a small key set (as real
        // conversations do), so serialized state must stay tiny (spec §9.1 / §21.4).
        for (var i = 1; i <= 5_000; i++)
        {
            var facts = new List<MemoryFact>
            {
                new("entity", "service", "Payments"),
                new("decision", "severityFilter", "Sev-2 only"),
                new("resourceId", "draftMessageId", $"AAMk-{i % 7}"),
                new("openTask", "followup", "send after confirm"),
            };
            state.AppendTurn(new TurnRecord($"turn-{i}", i, "user text here", "assistant reply here", DateTimeOffset.UtcNow, facts));
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(state, Web);

        Assert.True(state.Turns.Count <= ConversationState.MaxRetainedTurns);
        Assert.True(bytes.Length < 800 * 1024, $"serialized state was {bytes.Length} bytes");
    }

    [Fact]
    public void IsDuplicate_IsTrueOnlyOnSecondAndLaterOccurrences()
    {
        var state = new ConversationState();

        Assert.False(state.IsDuplicate("msg-1"));
        Assert.True(state.IsDuplicate("msg-1"));
        Assert.True(state.IsDuplicate("msg-1"));
        Assert.False(state.IsDuplicate("msg-2"));
    }

    [Fact]
    public void SeenClientMsgIds_RingStaysBounded()
    {
        var state = new ConversationState();

        for (var i = 0; i < ConversationState.MaxSeenClientMsgIds + 50; i++)
        {
            Assert.False(state.IsDuplicate($"msg-{i}"));
        }

        Assert.Equal(ConversationState.MaxSeenClientMsgIds, state.SeenClientMsgIds.Count);
    }

    [Fact]
    public void NextTurnIndex_ReturnsThenIncrements()
    {
        var state = new ConversationState();

        Assert.Equal(1, state.NextTurnIndex());
        Assert.Equal(2, state.NextTurnIndex());
        Assert.Equal(3, state.NextTurnIndex());
    }

    [Fact]
    public void AppendTurn_MergesFactsByKindAndKey()
    {
        var state = new ConversationState();

        state.AppendTurn(new TurnRecord("turn-1", 1, "u", "a", DateTimeOffset.UtcNow,
            new List<MemoryFact> { new("entity", "service", "Payments") }));
        state.AppendTurn(new TurnRecord("turn-2", 2, "u", "a", DateTimeOffset.UtcNow,
            new List<MemoryFact> { new("entity", "service", "Billing") }));

        var fact = Assert.Single(state.Facts, f => f is { Kind: "entity", Key: "service" });
        Assert.Equal("Billing", fact.Value);
    }

    [Fact]
    public void GetDigest_ReturnsCheckpointFactsAndRecentTurns()
    {
        var state = new ConversationState();
        state.RecordCheckpoint(new CheckpointMirror("ckpt-1", "T", "summary", DateTimeOffset.UtcNow));
        state.AppendTurn(new TurnRecord("turn-1", 1, "u", "a", DateTimeOffset.UtcNow,
            new List<MemoryFact> { new("entity", "service", "Payments") }));

        var digest = state.GetDigest();

        Assert.NotNull(digest.Checkpoint);
        Assert.Equal("ckpt-1", digest.Checkpoint!.CheckpointId);
        Assert.Single(digest.Facts);
        Assert.Single(digest.RecentTurns);
    }

    [Fact]
    public void RecordCheckpoint_ReplacesLatestOnly()
    {
        var state = new ConversationState();
        state.RecordCheckpoint(new CheckpointMirror("ckpt-1", "A", "s1", DateTimeOffset.UtcNow));
        state.RecordCheckpoint(new CheckpointMirror("ckpt-2", "B", "s2", DateTimeOffset.UtcNow));

        Assert.Equal("ckpt-2", state.Checkpoint!.CheckpointId);
    }

    [Fact]
    public void TokenLease_SerializesConcurrentAcquirers_SecondWaitsThenExpires()
    {
        var state = new TokenLeaseState();
        var t0 = DateTimeOffset.UtcNow;
        var ttl = TimeSpan.FromSeconds(60);

        Assert.True(state.Acquire(t0, ttl));                       // first holder
        Assert.False(state.Acquire(t0.AddSeconds(10), ttl));       // second must wait (held)
        Assert.True(state.Acquire(t0.AddSeconds(61), ttl));        // stale lease expired -> acquirable
    }

    [Fact]
    public void TokenLease_Release_FreesTheLease()
    {
        var state = new TokenLeaseState();
        var t0 = DateTimeOffset.UtcNow;
        var ttl = TimeSpan.FromSeconds(60);

        Assert.True(state.Acquire(t0, ttl));
        state.Release();
        Assert.True(state.Acquire(t0.AddSeconds(1), ttl));
    }

    [Fact]
    public void Idempotency_Complete_MakesSubsequentTryBeginReturnAlreadyDone()
    {
        var state = new IdempotencyState();
        var result = new PayloadRef { Kind = PayloadKind.Inline, Inline = "done", Sha256 = "abc" };

        var first = state.TryBegin();
        Assert.Equal(IdempotencyStatus.Started, first.Status);
        Assert.Null(first.Result);

        state.Complete(result);

        var second = state.TryBegin();
        Assert.Equal(IdempotencyStatus.AlreadyDone, second.Status);
        Assert.Equal("done", second.Result!.Inline);
    }

    [Fact]
    public void ApprovalRegistry_RaisesOnceWhenQuorumReached()
    {
        var state = new ApprovalRegistryState();
        state.SetRequired(2);

        Assert.False(state.Record(new ApprovalDecision(true, "a", null, DateTimeOffset.UtcNow)));
        Assert.True(state.Record(new ApprovalDecision(true, "b", null, DateTimeOffset.UtcNow)));
        Assert.False(state.Record(new ApprovalDecision(true, "c", null, DateTimeOffset.UtcNow)));
    }
}

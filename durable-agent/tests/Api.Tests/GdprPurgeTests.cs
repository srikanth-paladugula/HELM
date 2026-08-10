using DurableAgent.Api.Gdpr;
using DurableAgent.Contracts;
using DurableAgent.Shared.Cosmos;
using Microsoft.Extensions.Logging.Abstractions;

namespace DurableAgent.Api.Tests;

/// <summary>Tests for the GDPR hard-purge escalation (spec Appendix C / 13c).</summary>
public sealed class GdprPurgeTests
{
    [Fact]
    public async Task PurgeAsync_Terminates_DeletesStores_AndPurgesTelemetry()
    {
        var terminator = new FakeTerminator();
        var transcript = new FakeTranscriptStore();
        var conversations = new FakeConversationStore();
        var telemetry = new FakePurger();
        var sut = new GdprPurgeService(terminator, transcript, conversations, new FakeProgressStore(), telemetry, NullLogger<GdprPurgeService>.Instance);

        var purgeId = await sut.PurgeAsync("oid-1", "conv-1", CancellationToken.None);

        Assert.Equal(1, terminator.Calls);
        Assert.Equal("conv-1", transcript.DeletedConversationId);
        Assert.Equal(("oid-1", "conv-1"), conversations.Deleted);
        Assert.Equal("conv-1", telemetry.PurgedConversationId);
        Assert.Equal(telemetry.LastPurgeId, purgeId);
    }

    [Fact]
    public async Task PurgeAsync_IsIdempotentWhenAlreadyGone()
    {
        // Terminator swallows missing/terminal; stores are no-ops here — a second purge must not throw.
        var sut = new GdprPurgeService(
            new FakeTerminator(), new FakeTranscriptStore(), new FakeConversationStore(),
            new FakeProgressStore(), new FakePurger(), NullLogger<GdprPurgeService>.Instance);

        await sut.PurgeAsync("oid-1", "conv-1", CancellationToken.None);
        await sut.PurgeAsync("oid-1", "conv-1", CancellationToken.None);
    }

    private sealed class FakeTerminator : IInstanceTerminator
    {
        public int Calls { get; private set; }

        public Task TerminateAsync(string instanceId, CancellationToken ct)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakePurger : IAppInsightsPurger
    {
        public string? PurgedConversationId { get; private set; }
        public string LastPurgeId { get; private set; } = string.Empty;

        public Task<string> SubmitPurgeAsync(string conversationId, CancellationToken ct)
        {
            PurgedConversationId = conversationId;
            LastPurgeId = Guid.NewGuid().ToString("N");
            return Task.FromResult(LastPurgeId);
        }
    }

    private sealed class FakeTranscriptStore : ITranscriptStore
    {
        public string? DeletedConversationId { get; private set; }

        public Task AppendAsync(MessageRecord message, CancellationToken ct) => Task.CompletedTask;

        public Task<Page<MessageRecord>> ReadAsync(string conversationId, string? cursor, int limit, CancellationToken ct) =>
            Task.FromResult(new Page<MessageRecord>([], null));

        public Task DeleteConversationAsync(string conversationId, CancellationToken ct)
        {
            DeletedConversationId = conversationId;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeConversationStore : IConversationStore
    {
        public (string OwnerOid, string ConversationId)? Deleted { get; private set; }

        public Task UpsertAsync(ConversationSummary conversation, CancellationToken ct) => Task.CompletedTask;

        public Task<ConversationSummary?> GetAsync(string ownerOid, string conversationId, CancellationToken ct) =>
            Task.FromResult<ConversationSummary?>(null);

        public Task<Page<ConversationSummary>> ListAsync(string ownerOid, string? cursor, int limit, CancellationToken ct) =>
            Task.FromResult(new Page<ConversationSummary>([], null));

        public Task DeleteAsync(string ownerOid, string conversationId, CancellationToken ct)
        {
            Deleted = (ownerOid, conversationId);
            return Task.CompletedTask;
        }

        public Task<ConversationSummary?> GetByIdAsync(string conversationId, CancellationToken ct) =>
            Task.FromResult<ConversationSummary?>(null);
    }

    private sealed class FakeProgressStore : IProgressStore
    {
        public Task AppendAsync(ProgressEvent progress, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<ProgressEvent>> ListAsync(string conversationId, long afterSeq, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ProgressEvent>>([]);

        public Task DeleteConversationAsync(string conversationId, CancellationToken ct) => Task.CompletedTask;
    }
}

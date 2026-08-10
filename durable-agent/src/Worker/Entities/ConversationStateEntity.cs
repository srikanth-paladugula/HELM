using DurableAgent.Contracts;
using DurableAgent.Shared.Cosmos;
using Microsoft.DurableTask.Entities;
using System.Text.Json.Serialization;

namespace DurableAgent.Worker.Entities;

/// <summary>
/// The durable rehydration state for one conversation (spec §9.1). Mirrors the SDK's latest
/// checkpoint summary, accumulates typed facts, and keeps only the last few turns — never full
/// history and never tool-response bodies (§15.4). Kept well under the 800 KB entity limit.
/// </summary>
/// <remarks>
/// <b>Dedup design assumption (§F6):</b> the in-entity ring (<see cref="MaxSeenClientMsgIds"/> = 200)
/// covers the first 200 messages per instance, which is sufficient for typical agent use. For
/// conversations that approach saturation (<see cref="NearRingSaturationThreshold"/>), the entity
/// additionally records and checks message ids in the Cosmos-backed
/// <see cref="IMessageDeduplicationStore"/> so that dedup ring wrap-around cannot allow replays.
/// </remarks>
public sealed class ConversationState
{
    /// <summary>Max distinct client message ids retained for de-duplication (bounded ring).</summary>
    public const int MaxSeenClientMsgIds = 200;

    /// <summary>
    /// When <see cref="NextIndex"/> exceeds this threshold the Cosmos overflow dedup store is also
    /// consulted (§F6).
    /// </summary>
    public const int NearRingSaturationThreshold = 180;

    /// <summary>Max recent turns retained verbatim for continuity.</summary>
    public const int MaxRetainedTurns = 8;

    /// <summary>Recent verbatim turns (bounded to <see cref="MaxRetainedTurns"/>).</summary>
    public IList<TurnRecord> Turns { get; } = new List<TurnRecord>();

    /// <summary>The accumulated, typed fact store (survives compaction).</summary>
    public IList<MemoryFact> Facts { get; } = new List<MemoryFact>();

    /// <summary>The latest mirrored SDK checkpoint summary, if any.</summary>
    public CheckpointMirror? Checkpoint { get; set; }

    /// <summary>Bounded ring of recently seen client message ids for dedupe.</summary>
    /// <remarks>
    /// Kept as <see cref="IList{T}"/> (not <c>IReadOnlyList</c>) because the Durable Task SDK
    /// deserializes entity state by populating the existing collection instance (no-setter pattern).
    /// Mutate only through <see cref="IsDuplicate"/>; external callers should use
    /// <see cref="ConversationStateEntity.IsDuplicateAsync"/> instead.
    /// </remarks>
    public IList<string> SeenClientMsgIds { get; } = new List<string>();

    /// <summary>O(1) lookup cache over <see cref="SeenClientMsgIds"/>; rebuilt lazily after deserialization.</summary>
    [JsonIgnore]
    private HashSet<string>? _seenSetCache;

    /// <summary>The next monotonic turn index (1-based).</summary>
    public int NextIndex { get; set; } = 1;

    /// <summary>Whether the conversation has been marked dormant (TTL) but retains its digest.</summary>
    public bool Dormant { get; set; }

    /// <summary>Links a resumed instance back to the original logical conversation (§5 resume).</summary>
    public string? ResumeChainId { get; set; }

    /// <summary>Returns the current turn index and advances the counter.</summary>
    /// <returns>The turn index to use for the next turn.</returns>
    public int NextTurnIndex()
    {
        var index = NextIndex;
        NextIndex = index + 1;
        return index;
    }

    /// <summary>
    /// Returns whether a client message id was already seen in the in-memory ring; otherwise records
    /// it. Does NOT check the Cosmos overflow store — that is handled by the entity wrapper
    /// <see cref="ConversationStateEntity.IsDuplicateAsync"/>.
    /// </summary>
    /// <param name="clientMsgId">The client-supplied message id.</param>
    /// <returns><see langword="true"/> only on the second and later occurrences.</returns>
    public bool IsDuplicate(string clientMsgId)
    {
        // Lazy-build the HashSet from the serialised list after each deserialization (§Q9).
        _seenSetCache ??= new HashSet<string>(SeenClientMsgIds, StringComparer.Ordinal);

        if (!_seenSetCache.Add(clientMsgId))
        {
            return true; // Already present — duplicate.
        }

        // Keep the serialised list in sync (required for DTS state persistence).
        SeenClientMsgIds.Add(clientMsgId);
        if (SeenClientMsgIds.Count > MaxSeenClientMsgIds)
        {
            // Evict the oldest entry (index 0) from both the list and the lookup set.
            _seenSetCache.Remove(SeenClientMsgIds[0]);
            SeenClientMsgIds.RemoveAt(0);
        }

        return false;
    }

    /// <summary>Builds the rehydration digest: latest checkpoint + all facts + recent turns.</summary>
    /// <returns>The conversation digest used to re-prime an evicted session.</returns>
    public ConversationDigest GetDigest() =>
        new(Checkpoint, Facts.ToList(), Turns.ToList());

    /// <summary>Appends a turn record and merges its extracted facts (spec §9.1.1).</summary>
    /// <param name="turn">The completed turn record with its extracted facts.</param>
    public void AppendTurn(TurnRecord turn)
    {
        ArgumentNullException.ThrowIfNull(turn);

        Turns.Add(turn);
        while (Turns.Count > MaxRetainedTurns)
        {
            Turns.RemoveAt(0);
        }

        foreach (var fact in turn.FactsExtracted)
        {
            MergeFact(fact);
        }
    }

    /// <summary>Replaces the single latest checkpoint mirror (spec §9.1.1).</summary>
    /// <param name="mirror">The SDK checkpoint summary read from the session workspace.</param>
    public void RecordCheckpoint(CheckpointMirror mirror) => Checkpoint = mirror;

    /// <summary>Marks the conversation dormant, retaining the digest for resume.</summary>
    public void MarkDormant() => Dormant = true;

    private void MergeFact(MemoryFact fact)
    {
        for (var i = 0; i < Facts.Count; i++)
        {
            if (Facts[i].Kind == fact.Kind && Facts[i].Key == fact.Key)
            {
                Facts[i] = fact;
                return;
            }
        }

        Facts.Add(fact);
    }
}

/// <summary>
/// Durable entity wrapper over <see cref="ConversationState"/> (spec §9.1). Operations are dispatched
/// by name; all logic lives on the state POCO for testability.
/// </summary>
public sealed class ConversationStateEntity : TaskEntity<ConversationState>
{
    private readonly IMessageDeduplicationStore _dedupStore;

    /// <summary>Initializes the entity.</summary>
    /// <param name="dedupStore">
    /// Cosmos-backed overflow dedup store consulted when the in-entity ring approaches saturation
    /// (§F6, <see cref="ConversationState.NearRingSaturationThreshold"/>).
    /// </param>
    public ConversationStateEntity(IMessageDeduplicationStore dedupStore)
    {
        _dedupStore = dedupStore ?? throw new ArgumentNullException(nameof(dedupStore));
    }

    /// <inheritdoc />
    protected override ConversationState InitializeState(TaskEntityOperation entityOperation) => new();

    /// <summary>Returns the current turn index and advances the counter.</summary>
    /// <returns>The next turn index.</returns>
    public int NextTurnIndex() => State.NextTurnIndex();

    /// <summary>
    /// Backward-compatible dedupe operation used by the current orchestrator call signature.
    /// </summary>
    /// <param name="clientMsgId">The client-supplied message id.</param>
    /// <returns><see langword="true"/> only on the second and later occurrences.</returns>
    public bool IsDuplicate(string clientMsgId) => State.IsDuplicate(clientMsgId);

    /// <summary>
    /// Returns whether a client message id was already seen; otherwise records it. Uses the in-entity
    /// ring for the first <see cref="ConversationState.NearRingSaturationThreshold"/> messages and
    /// additionally consults the Cosmos overflow store beyond that threshold (§F6).
    /// </summary>
    /// <param name="conversationId">The conversation id (needed for the Cosmos key).</param>
    /// <param name="clientMsgId">The client-supplied message id.</param>
    /// <param name="conversationTtl">
    /// TTL applied to Cosmos records so they expire with the conversation.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> only on the second and later occurrences.</returns>
    /// <remarks>
    /// Dual-write (§Q13): when the overflow path is active the id is recorded in both the
    /// in-entity ring (fast in-process lookup) and the Cosmos dedup store (durable coverage across
    /// replicas and restarts). The ring evicts the id after
    /// <see cref="ConversationState.MaxSeenClientMsgIds"/> newer entries; Cosmos retains it for
    /// the conversation TTL.
    /// </remarks>
    public async Task<bool> IsDuplicateAsync(string conversationId, string clientMsgId, TimeSpan conversationTtl, CancellationToken ct)
    {
        // Fast path: ring check (covers the first MaxSeenClientMsgIds messages exactly).
        if (State.IsDuplicate(clientMsgId))
        {
            return true;
        }

        // Overflow path: when the ring is near saturation, also consult the Cosmos dedup store
        // so wrap-around cannot allow a replay (§F6).
        if (State.NextIndex > ConversationState.NearRingSaturationThreshold)
        {
            return await _dedupStore.IsDuplicateAsync(conversationId, clientMsgId, conversationTtl, ct)
                .ConfigureAwait(false);
        }

        return false;
    }

    /// <summary>Builds the rehydration digest.</summary>
    /// <returns>The conversation digest.</returns>
    public ConversationDigest GetDigest() => State.GetDigest();

    /// <summary>Appends a turn record and merges its extracted facts.</summary>
    /// <param name="turn">The completed turn record.</param>
    public void AppendTurn(TurnRecord turn) => State.AppendTurn(turn);

    /// <summary>Replaces the latest checkpoint mirror.</summary>
    /// <param name="mirror">The checkpoint summary.</param>
    public void RecordCheckpoint(CheckpointMirror mirror) => State.RecordCheckpoint(mirror);

    /// <summary>Marks the conversation dormant.</summary>
    public void MarkDormant() => State.MarkDormant();
}


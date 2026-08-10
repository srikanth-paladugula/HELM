namespace DurableAgent.Contracts;

/// <summary>
/// One durable turn record kept in <c>ConversationStateEntity</c> for rehydration continuity
/// (spec §4.4). Stores the typed facts extracted, never tool-response bodies (§15.4).
/// </summary>
/// <param name="TurnId">The turn id.</param>
/// <param name="Index">Monotonic turn index.</param>
/// <param name="UserText">The user's message text (or a trimmed form).</param>
/// <param name="AssistantText">The assistant's reply text (or a trimmed form).</param>
/// <param name="At">When the turn completed.</param>
/// <param name="FactsExtracted">Facts persisted from this turn.</param>
public record TurnRecord(
    string TurnId, int Index, string UserText, string AssistantText,
    DateTimeOffset At, IReadOnlyList<MemoryFact> FactsExtracted);

/// <summary>
/// A typed, durable fact re-injected on session rehydration — NOT prose (spec §4.4, mitigates C3).
/// </summary>
/// <param name="Kind">Fact category: <c>entity</c>, <c>decision</c>, <c>openTask</c>, <c>resourceId</c>, or <c>preference</c>.</param>
/// <param name="Key">The fact key.</param>
/// <param name="Value">The fact value.</param>
public record MemoryFact(string Kind, string Key, string Value);

/// <summary>
/// Mirrors the SDK's last compaction checkpoint for rehydration (spec §4.4). Carries only what
/// re-primes an evicted session — never tool-response bodies (those are audit-only, §15.4).
/// </summary>
/// <param name="CheckpointId">The SDK checkpoint id.</param>
/// <param name="Title">The checkpoint title.</param>
/// <param name="SdkSummary">The SDK's compacted summary at the checkpoint.</param>
/// <param name="At">When the checkpoint was written.</param>
public record CheckpointMirror(string CheckpointId, string Title, string SdkSummary, DateTimeOffset At);

/// <summary>
/// The rehydration digest that re-primes an evicted Copilot session (spec §4.4). Composed of the
/// last checkpoint mirror, the durable fact store, and a few recent turns for continuity.
/// </summary>
/// <param name="Checkpoint">The SDK's compacted summary at the last checkpoint, if any.</param>
/// <param name="Facts">The durable fact store (survives compaction).</param>
/// <param name="RecentTurns">A few recent turns for continuity.</param>
public record ConversationDigest(
    CheckpointMirror? Checkpoint,
    IReadOnlyList<MemoryFact> Facts,
    IReadOnlyList<TurnRecord> RecentTurns);

namespace DurableAgent.Contracts;

/// <summary>
/// The well-known <see cref="ProgressEvent.Kind"/> values for an intra-turn progress event.
/// Progress is a best-effort, non-durable UX signal distinct from the durable transcript (§13.2, §15.4):
/// it carries reasoning/plan/tool/milestone metadata only — never tool-response bodies or secrets.
/// </summary>
public static class ProgressKinds
{
    /// <summary>A turn-level milestone (e.g. "Working on your request", "Awaiting approval").</summary>
    public const string Milestone = "milestone";

    /// <summary>A coalesced chunk of the model's streamed reasoning/thought text.</summary>
    public const string Reasoning = "reasoning";

    /// <summary>A tool invocation lifecycle update (name + phase; never args/response bodies).</summary>
    public const string Tool = "tool";

    /// <summary>A plan / step update emitted by the agent.</summary>
    public const string Plan = "plan";
}

/// <summary>
/// One intra-turn progress event surfaced to the UI as a live "background processing" feed and a
/// persisted, collapsible activity log under the turn's message. Stored in the Cosmos
/// <c>progress</c> container (PK <c>/conversationId</c>, container TTL) and relayed to the client by
/// the API. This is metadata only: tool bodies and secrets are never recorded here (§15.4, §16).
/// </summary>
public record ProgressEvent
{
    /// <summary>Stable document id (<c>{turnId}-{seq}</c>) so re-emits upsert idempotently.</summary>
    public string Id { get; init; } = "";

    /// <summary>The owning conversation (partition key).</summary>
    public string ConversationId { get; init; } = "";

    /// <summary>The turn this event belongs to (groups the activity log under a message).</summary>
    public string TurnId { get; init; } = "";

    /// <summary>Monotonic ordering key within a conversation (clients sort + tail by this).</summary>
    public long Seq { get; init; }

    /// <summary>One of <see cref="ProgressKinds"/>.</summary>
    public string Kind { get; init; } = "";

    /// <summary>Free-form text for milestone / reasoning / plan kinds.</summary>
    public string? Text { get; init; }

    /// <summary>The tool name for <see cref="ProgressKinds.Tool"/> events.</summary>
    public string? ToolName { get; init; }

    /// <summary>Lifecycle phase for tool events: <c>started</c>, <c>finished</c>, or <c>failed</c>.</summary>
    public string? Phase { get; init; }

    /// <summary>Whether a tool event is a mutating/high-impact call (best-effort classification).</summary>
    public bool Mutating { get; init; }

    /// <summary>Event timestamp (UTC).</summary>
    public DateTimeOffset At { get; init; }
}

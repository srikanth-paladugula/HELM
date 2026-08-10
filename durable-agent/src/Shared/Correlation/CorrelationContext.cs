namespace DurableAgent.Shared.Correlation;

/// <summary>
/// The mandatory correlation dimensions stamped on every span/log/metric (spec §3.4, §15.1):
/// <c>conversationId</c>, <c>instanceId</c>, <c>oid</c>, <c>turnId</c>, and (inside activities)
/// <c>sessionId</c>. No component may emit telemetry without these where applicable.
/// </summary>
public readonly record struct CorrelationScope
{
    /// <summary>Conversation id (also the DTS instance id).</summary>
    public string? ConversationId { get; init; }

    /// <summary>DTS orchestration instance id.</summary>
    public string? InstanceId { get; init; }

    /// <summary>Entra object id of the user.</summary>
    public string? Oid { get; init; }

    /// <summary>Current turn id, when inside a turn.</summary>
    public string? TurnId { get; init; }

    /// <summary>Copilot session id, when inside an activity.</summary>
    public string? SessionId { get; init; }
}

/// <summary>
/// Ambient, framework-neutral correlation context (spec §3.4). The API's correlation middleware
/// and the worker seed this from request/orchestration inputs; the OTel enrichment processor
/// (<see cref="CorrelationEnrichmentProcessor"/>) reads it to stamp every span.
/// </summary>
public static class CorrelationContext
{
    private static readonly AsyncLocal<CorrelationScope> Ambient = new();

    /// <summary>Telemetry tag names shared across API, worker, and exporters.</summary>
    public static class Tags
    {
        /// <summary>Conversation id tag.</summary>
        public const string ConversationId = "conversationId";

        /// <summary>Instance id tag.</summary>
        public const string InstanceId = "instanceId";

        /// <summary>User object id tag.</summary>
        public const string Oid = "oid";

        /// <summary>Turn id tag.</summary>
        public const string TurnId = "turnId";

        /// <summary>Session id tag.</summary>
        public const string SessionId = "sessionId";
    }

    /// <summary>The current ambient correlation scope.</summary>
    public static CorrelationScope Current => Ambient.Value;

    /// <summary>Replaces the ambient scope for the current async flow.</summary>
    /// <param name="scope">The scope to set.</param>
    public static void Set(CorrelationScope scope) => Ambient.Value = scope;

    /// <summary>Merges non-null fields of <paramref name="scope"/> into the current ambient scope.</summary>
    /// <param name="scope">The partial scope to merge.</param>
    public static void Enrich(CorrelationScope scope)
    {
        var c = Ambient.Value;
        Ambient.Value = new CorrelationScope
        {
            ConversationId = scope.ConversationId ?? c.ConversationId,
            InstanceId = scope.InstanceId ?? c.InstanceId,
            Oid = scope.Oid ?? c.Oid,
            TurnId = scope.TurnId ?? c.TurnId,
            SessionId = scope.SessionId ?? c.SessionId,
        };
    }
}

namespace DurableAgent.Contracts;

/// <summary>
/// Compaction policy bound from configuration (spec §4.6, §18). We do NOT implement compaction —
/// the Copilot CLI does (~80% auto). We only enable persistent sessions so checkpoints survive and
/// resume, and optionally compact proactively before a long park. There is no turn-count knob.
/// </summary>
public record CompactionPolicy
{
    /// <summary>Enable infinite/persistent sessions so checkpoints survive and are resumable.</summary>
    public bool InfiniteSessionsEnabled { get; init; } = true;

    /// <summary>Background auto-compaction threshold at <c>createSession</c> (CLI default 0.80).</summary>
    public double BackgroundCompactionThreshold { get; init; } = 0.80;

    /// <summary>Call <c>session.Rpc.Compaction.Compact()</c> before a long park (issue #488).</summary>
    public bool ProactiveCompactBeforePark { get; init; } = true;
}

/// <summary>
/// Projected from the SDK's <c>session.compaction_start</c> / <c>session.compaction_complete</c>
/// events (spec §4.6). The <see cref="CheckpointMirror"/> itself is defined in §4.4.
/// </summary>
/// <param name="CheckpointId">The SDK checkpoint id.</param>
/// <param name="Title">The checkpoint title.</param>
/// <param name="BeforeTokens">Context token count before compaction, if reported.</param>
/// <param name="AfterTokens">Context token count after compaction, if reported.</param>
/// <param name="At">When the compaction completed.</param>
public record CompactionEvent(
    string CheckpointId, string Title,
    int? BeforeTokens, int? AfterTokens, DateTimeOffset At);

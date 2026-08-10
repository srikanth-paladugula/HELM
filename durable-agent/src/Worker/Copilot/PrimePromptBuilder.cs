using System.Text;
using DurableAgent.Contracts;

namespace DurableAgent.Worker.Copilot;

/// <summary>
/// Builds the cold-start prime prompt from the rehydration digest (spec §11.3):
/// <c>[Checkpoint] + [Facts] + [Recent] + [User]</c>. Tool-response bodies are never re-injected
/// (audit-only, §15.4). Pure logic — unit-testable.
/// </summary>
public static class PrimePromptBuilder
{
    /// <summary>Builds the prime prompt, or returns just the user prompt when the digest is empty.</summary>
    /// <param name="digest">The rehydration digest.</param>
    /// <param name="userPrompt">The current user prompt.</param>
    /// <returns>The prime prompt.</returns>
    public static string Build(ConversationDigest digest, string userPrompt)
    {
        ArgumentNullException.ThrowIfNull(digest);

        if (IsEmpty(digest))
        {
            return userPrompt;
        }

        var sb = new StringBuilder();
        sb.Append("[Checkpoint]\n").Append(digest.Checkpoint?.SdkSummary ?? string.Empty).Append('\n');
        sb.Append("[Facts]\n").Append(RenderFacts(digest.Facts)).Append('\n');
        sb.Append("[Recent]\n").Append(RenderTurns(digest.RecentTurns)).Append('\n');
        sb.Append("[User]\n").Append(userPrompt);
        return sb.ToString();
    }

    private static bool IsEmpty(ConversationDigest digest) =>
        digest.Checkpoint is null && digest.Facts.Count == 0 && digest.RecentTurns.Count == 0;

    private static string RenderFacts(IReadOnlyList<MemoryFact> facts)
    {
        var sb = new StringBuilder();
        foreach (var fact in facts)
        {
            sb.Append("- ").Append(fact.Kind).Append('/').Append(fact.Key).Append(": ").Append(fact.Value).Append('\n');
        }

        return sb.ToString();
    }

    private static string RenderTurns(IReadOnlyList<TurnRecord> turns)
    {
        var sb = new StringBuilder();
        foreach (var turn in turns)
        {
            sb.Append("U: ").Append(turn.UserText).Append('\n');
            sb.Append("A: ").Append(turn.AssistantText).Append('\n');
        }

        return sb.ToString();
    }
}

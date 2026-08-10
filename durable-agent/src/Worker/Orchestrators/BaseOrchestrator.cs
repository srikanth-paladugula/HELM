using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DurableAgent.Contracts;
using DurableAgent.Worker.Entities;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Entities;

namespace DurableAgent.Worker.Orchestrators;

/// <summary>
/// Shared base for version-suffixed orchestrators (spec §8.1). Holds <b>only pure, deterministic
/// helpers</b> that compute values — never anything that schedules a durable operation
/// (<c>CallActivity</c>/<c>WaitForExternalEvent</c>/<c>CreateTimer</c>). The durable call sequence is
/// frozen per concrete version so a shared edit can never break in-flight instances (C1).
/// </summary>
public abstract class BaseOrchestrator : TaskOrchestrator<AgentInput, object?>
{
    /// <summary>System.Text.Json options used for deterministic digest/prompt packing.</summary>
    protected static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The conversation state entity id for a conversation.</summary>
    /// <param name="input">The agent input.</param>
    /// <returns>The entity instance id.</returns>
    protected static EntityInstanceId StateId(AgentInput input) =>
        new(nameof(ConversationStateEntity), input.ConversationId);

    /// <summary>Packs a string into an inline <see cref="PayloadRef"/> (deterministic; no I/O).</summary>
    /// <param name="content">The content.</param>
    /// <returns>The inline payload reference.</returns>
    protected static PayloadRef PackInline(string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return new PayloadRef
        {
            Kind = PayloadKind.Inline,
            Inline = content,
            ContentType = "text/plain",
            SizeBytes = bytes.Length,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
        };
    }

    /// <summary>Packs a digest into an inline JSON <see cref="PayloadRef"/> (deterministic; no I/O).</summary>
    /// <param name="digest">The conversation digest.</param>
    /// <returns>The inline payload reference.</returns>
    protected static PayloadRef PackDigest(ConversationDigest digest) =>
        PackInline(JsonSerializer.Serialize(digest, Json));

    /// <summary>Builds a turn request with a replay-stable idempotency key (deterministic).</summary>
    /// <param name="input">The agent input.</param>
    /// <param name="turnId">The turn id.</param>
    /// <param name="promptText">The prompt text.</param>
    /// <param name="digest">The rehydration digest.</param>
    /// <returns>The turn request.</returns>
    protected static TurnRequest BuildTurnRequest(AgentInput input, string turnId, string promptText, ConversationDigest digest) =>
        new(
            input.OwnerOid, input.ConversationId, turnId, input.Persona,
            Prompt: PackInline(promptText), MemoryDigest: PackDigest(digest),
            IdempotencyKey: $"ik-{turnId}-runturn");
}

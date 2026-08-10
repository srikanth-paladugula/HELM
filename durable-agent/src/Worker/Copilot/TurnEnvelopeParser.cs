using System.Text.Json;
using DurableAgent.Contracts;

namespace DurableAgent.Worker.Copilot;

/// <summary>The result of parsing a turn envelope (spec §11.6).</summary>
/// <param name="Envelope">The parsed (or fallback) envelope.</param>
/// <param name="ParsedOk">Whether the structured output parsed and validated; false triggers the fallback.</param>
public sealed record EnvelopeParseResult(TurnEnvelope Envelope, bool ParsedOk);

/// <summary>
/// Parses the structured-output turn envelope (spec §11.6). On absent/malformed/invalid output it
/// falls back to treating the whole response as the assistant reply, so a parse failure never drops
/// the conversation. Pure logic — unit-testable.
/// </summary>
public static class TurnEnvelopeParser
{
    private const int CheckpointSummaryMaxLength = 4000;

    /// <summary>Parses the model response into a <see cref="TurnEnvelope"/>.</summary>
    /// <param name="response">The raw model response.</param>
    /// <returns>The parse result (with the fallback envelope when parsing fails).</returns>
    public static EnvelopeParseResult Parse(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
        {
            return Fallback(response ?? string.Empty);
        }

        try
        {
            using var doc = JsonDocument.Parse(response);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Fallback(response);
            }

            var assistant = root.GetProperty("assistant").GetString() ?? string.Empty;
            var directivesEl = root.GetProperty("directives");
            var terminal = directivesEl.GetProperty("terminal").GetBoolean(); // required by schema

            var needsApproval = GetBool(directivesEl, "needsApproval");
            var approval = ParseApproval(directivesEl);
            var handoffTo = GetString(directivesEl, "handoffTo");
            var followupAt = GetDateTime(directivesEl, "followupAt");

            var facts = ParseFacts(root);
            var checkpointSummary = Truncate(GetString(root, "checkpointSummary") ?? string.Empty);

            var directives = new DirectiveBlock(needsApproval, approval, handoffTo, null, followupAt, terminal);
            return new EnvelopeParseResult(new TurnEnvelope(assistant, directives, facts, checkpointSummary), ParsedOk: true);
        }
        catch (JsonException)
        {
            return Fallback(response);
        }
        catch (KeyNotFoundException)
        {
            return Fallback(response);
        }
        catch (InvalidOperationException)
        {
            return Fallback(response);
        }
    }

    private static EnvelopeParseResult Fallback(string response)
    {
        var directives = new DirectiveBlock(false, null, null, null, null, false);
        var envelope = new TurnEnvelope(response, directives, [], Truncate(response));
        return new EnvelopeParseResult(envelope, ParsedOk: false);
    }

    private static ApprovalRequest? ParseApproval(JsonElement directives)
    {
        if (!directives.TryGetProperty("approval", out var approval) || approval.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var action = GetString(approval, "action") ?? string.Empty;
        var summary = GetString(approval, "summary") ?? string.Empty;
        var approverOid = GetString(approval, "approverOid") ?? string.Empty;
        var slaHours = approval.TryGetProperty("slaHours", out var sla) && sla.ValueKind == JsonValueKind.Number
            ? sla.GetInt32()
            : 72;

        // ApprovalId + RequestedAt are assigned by the orchestrator (replay-stable, §8.4); Args are
        // replaced by the exact hook-captured tool arguments (§11.11.1).
        return new ApprovalRequest(
            ApprovalId: string.Empty, ToolName: action, Args: summary, Summary: summary,
            ApproverOid: approverOid, RequestedAt: default, Sla: TimeSpan.FromHours(slaHours));
    }

    private static List<MemoryFact> ParseFacts(JsonElement root)
    {
        var facts = new List<MemoryFact>();
        if (!root.TryGetProperty("facts", out var factsEl) || factsEl.ValueKind != JsonValueKind.Array)
        {
            return facts;
        }

        foreach (var item in factsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var kind = GetString(item, "kind");
            var key = GetString(item, "key");
            var value = GetString(item, "value");
            if (kind is not null && key is not null && value is not null)
            {
                facts.Add(new MemoryFact(kind, key, value));
            }
        }

        return facts;
    }

    private static bool GetBool(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.True;

    private static string? GetString(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static DateTimeOffset? GetDateTime(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String && el.TryGetDateTimeOffset(out var dto)
            ? dto
            : null;

    private static string Truncate(string text) =>
        text.Length <= CheckpointSummaryMaxLength ? text : text[..CheckpointSummaryMaxLength];
}

using DurableAgent.Worker.Copilot;

namespace DurableAgent.Worker.Tests.Copilot;

/// <summary>Tests for the Copilot integration core logic (spec §11.6, §11.11 — Phase 4 verify).</summary>
public sealed class CopilotTests
{
    private static readonly string[] AllowList = ["graph.listIncidents", "graph.readMail"];
    private static readonly string[] HighImpact = ["graph.draftMessage", "graph.sendMail"];

    [Fact]
    public void OnPreToolUse_DeniesToolOutsideAllowList()
    {
        var policy = new ToolPolicy(AllowList, HighImpact);

        var decision = policy.Evaluate("graph.deleteMailbox", new { id = "1" });

        Assert.Equal(ToolAccess.Deny, decision.Permission);
        Assert.False(decision.RequiresDurableApproval);
        Assert.Null(decision.Captured);
    }

    [Fact]
    public void OnPreToolUse_CapturesHighImpactToolForDurableApproval()
    {
        var policy = new ToolPolicy(AllowList.Concat(HighImpact).ToArray(), HighImpact);
        var args = new { to = "exec@contoso.com" };

        var decision = policy.Evaluate("graph.sendMail", args);

        Assert.Equal(ToolAccess.Deny, decision.Permission);
        Assert.True(decision.RequiresDurableApproval);
        Assert.NotNull(decision.Captured);
        Assert.Equal("graph.sendMail", decision.Captured!.ToolName);
        Assert.Same(args, decision.Captured.Args);
    }

    [Fact]
    public void OnPreToolUse_AllowsReadOnlyAllowListedTool()
    {
        var policy = new ToolPolicy(AllowList, HighImpact);

        var decision = policy.Evaluate("graph.listIncidents", null);

        Assert.Equal(ToolAccess.Allow, decision.Permission);
        Assert.False(decision.RequiresDurableApproval);
    }

    [Fact]
    public void OnPreToolUse_DeniesBeyondPerTurnBudget()
    {
        var policy = new ToolPolicy(AllowList, HighImpact, maxToolCallsPerTurn: 2);

        Assert.Equal(ToolAccess.Allow, policy.Evaluate("graph.listIncidents", null).Permission);
        Assert.Equal(ToolAccess.Allow, policy.Evaluate("graph.readMail", null).Permission);

        var overBudget = policy.Evaluate("graph.listIncidents", null);

        Assert.Equal(ToolAccess.Deny, overBudget.Permission);
        Assert.False(overBudget.RequiresDurableApproval);
        Assert.Contains("budget", overBudget.Reason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseTurnEnvelope_ParsesWellFormedEnvelope()
    {
        const string json = """
        {
          "assistant": "Found 3 open Sev-2 incidents.",
          "directives": { "needsApproval": false, "terminal": false },
          "facts": [ { "kind": "entity", "key": "service", "value": "Payments" } ],
          "checkpointSummary": "User asked about Sev-2 incidents."
        }
        """;

        var result = TurnEnvelopeParser.Parse(json);

        Assert.True(result.ParsedOk);
        Assert.Equal("Found 3 open Sev-2 incidents.", result.Envelope.Assistant);
        Assert.False(result.Envelope.Directives.Terminal);
        Assert.Single(result.Envelope.Facts);
        Assert.Equal("Payments", result.Envelope.Facts[0].Value);
    }

    [Fact]
    public void ParseTurnEnvelope_HandlesMalformedEnvelopeWithFallback()
    {
        const string raw = "I could not produce valid JSON but here is my answer.";

        var result = TurnEnvelopeParser.Parse(raw);

        Assert.False(result.ParsedOk);
        Assert.Equal(raw, result.Envelope.Assistant);
        Assert.False(result.Envelope.Directives.Terminal);
        Assert.Empty(result.Envelope.Facts);
        Assert.Equal(raw, result.Envelope.CheckpointSummary);
    }

    [Fact]
    public void ParseTurnEnvelope_MissingRequiredTerminal_FallsBack()
    {
        const string json = """{ "assistant": "hi", "directives": { }, "facts": [] }""";

        var result = TurnEnvelopeParser.Parse(json);

        Assert.False(result.ParsedOk);
        Assert.Equal(json, result.Envelope.Assistant);
    }

    [Fact]
    public void ParseTurnEnvelope_MapsApprovalDirective()
    {
        const string json = """
        {
          "assistant": "I need approval to send this.",
          "directives": {
            "needsApproval": true,
            "approval": { "action": "graph.sendMail", "summary": "Send exec note", "approverOid": "oid-1", "slaHours": 24 },
            "terminal": false
          },
          "facts": [],
          "checkpointSummary": "s"
        }
        """;

        var result = TurnEnvelopeParser.Parse(json);

        Assert.True(result.ParsedOk);
        Assert.True(result.Envelope.Directives.NeedsApproval);
        Assert.NotNull(result.Envelope.Directives.Approval);
        Assert.Equal("graph.sendMail", result.Envelope.Directives.Approval!.ToolName);
        Assert.Equal("oid-1", result.Envelope.Directives.Approval.ApproverOid);
        Assert.Equal(TimeSpan.FromHours(24), result.Envelope.Directives.Approval.Sla);
    }

    [Fact]
    public void SecretRedactor_RemovesKnownSecretPatterns()
    {
        const string input = "token=ghp_ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 and Authorization: Bearer abc.def.ghi";

        var redacted = SecretRedactor.Redact(input);

        Assert.DoesNotContain("ghp_ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789", redacted, StringComparison.Ordinal);
        Assert.Contains("***REDACTED***", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void PrimePromptBuilder_ReturnsUserPromptWhenDigestEmpty()
    {
        var digest = new Contracts.ConversationDigest(null, [], []);

        var prompt = PrimePromptBuilder.Build(digest, "hello");

        Assert.Equal("hello", prompt);
    }

    [Fact]
    public void PrimePromptBuilder_ComposesCheckpointFactsRecentAndUser()
    {
        var digest = new Contracts.ConversationDigest(
            new Contracts.CheckpointMirror("ckpt-1", "T", "the summary", DateTimeOffset.UtcNow),
            [new Contracts.MemoryFact("entity", "service", "Payments")],
            [new Contracts.TurnRecord("turn-1", 1, "hi", "hello back", DateTimeOffset.UtcNow, [])]);

        var prompt = PrimePromptBuilder.Build(digest, "next question");

        Assert.Contains("[Checkpoint]", prompt, StringComparison.Ordinal);
        Assert.Contains("the summary", prompt, StringComparison.Ordinal);
        Assert.Contains("[Facts]", prompt, StringComparison.Ordinal);
        Assert.Contains("entity/service: Payments", prompt, StringComparison.Ordinal);
        Assert.Contains("[Recent]", prompt, StringComparison.Ordinal);
        Assert.Contains("[User]", prompt, StringComparison.Ordinal);
        Assert.Contains("next question", prompt, StringComparison.Ordinal);
    }
}

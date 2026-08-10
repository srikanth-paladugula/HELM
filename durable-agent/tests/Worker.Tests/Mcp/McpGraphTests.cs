using System.Reflection;
using DurableAgent.Mcp.Graph;
using ModelContextProtocol.Server;

namespace DurableAgent.Worker.Tests.Mcp;

/// <summary>Tests for the reference MCP server tools (spec §12 — Phase 9 verify).</summary>
public sealed class McpGraphTests
{
    [Fact]
    public void WriteTool_AdvertisesMutatingAndAcceptsIdempotencyKey()
    {
        var method = typeof(GraphTools).GetMethod(nameof(GraphTools.SendMail))!;
        var attr = method.GetCustomAttribute<McpServerToolAttribute>()!;

        Assert.True(attr.Destructive);
        Assert.False(attr.ReadOnly);
        Assert.Contains(method.GetParameters(), p => p.Name == "idempotencyKey");
    }

    [Fact]
    public void WriteTool_HonorsIdempotencyKey()
    {
        var result = GraphTools.SendMail("exec@contoso.com", "Note", "Body", "ik-42");

        Assert.Contains("ik-42", result, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadTool_IsReadOnlyAndNotMutating()
    {
        var attr = typeof(GraphTools).GetMethod(nameof(GraphTools.ListMail))!.GetCustomAttribute<McpServerToolAttribute>()!;

        Assert.True(attr.ReadOnly);
        Assert.False(attr.Destructive);
    }
}

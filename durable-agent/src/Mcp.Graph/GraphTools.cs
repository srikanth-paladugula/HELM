using System.ComponentModel;
using ModelContextProtocol.Server;

namespace DurableAgent.Mcp.Graph;

/// <summary>
/// Reference Microsoft Graph MCP tools (spec §12). Read-only tools (mail/calendar/files) are the
/// default; write tools flip to mutating (<c>Destructive</c>) and accept an idempotency key so
/// <c>ExecuteApprovedAction</c> can invoke them idempotently after a durable approval (§10.3/§11.11.1).
/// The backing identity must never exceed the user's own rights (least privilege). Bodies here are
/// stubs — a production server calls Microsoft Graph with a least-privilege token.
/// </summary>
[McpServerToolType]
public static class GraphTools
{
    /// <summary>Lists the user's recent mail messages (read-only).</summary>
    /// <param name="top">Maximum number of messages.</param>
    /// <returns>A JSON array of message summaries.</returns>
    [McpServerTool(ReadOnly = true, Destructive = false)]
    [Description("List the user's recent mail messages (read-only).")]
    public static string ListMail([Description("Maximum number of messages.")] int top = 10) =>
        """[{"id":"m1","from":"ops@contoso.com","subject":"Sev-2 incident update"}]""";

    /// <summary>Lists upcoming calendar events (read-only).</summary>
    /// <param name="top">Maximum number of events.</param>
    /// <returns>A JSON array of event summaries.</returns>
    [McpServerTool(ReadOnly = true, Destructive = false)]
    [Description("List the user's upcoming calendar events (read-only).")]
    public static string ListCalendar([Description("Maximum number of events.")] int top = 10) =>
        """[{"id":"e1","subject":"Incident review","start":"2026-06-17T15:00:00Z"}]""";

    /// <summary>Lists the user's recent files (read-only).</summary>
    /// <param name="top">Maximum number of files.</param>
    /// <returns>A JSON array of file summaries.</returns>
    [McpServerTool(ReadOnly = true, Destructive = false)]
    [Description("List the user's recent files (read-only).")]
    public static string ListFiles([Description("Maximum number of files.")] int top = 10) =>
        """[{"id":"f1","name":"status-note.docx","webUrl":"https://contoso.sharepoint.com/f1"}]""";

    /// <summary>Drafts a mail message (mutating; requires durable approval).</summary>
    /// <param name="to">Recipient address.</param>
    /// <param name="subject">Message subject.</param>
    /// <param name="body">Message body.</param>
    /// <param name="idempotencyKey">Replay-stable idempotency key (honored to dedupe retries).</param>
    /// <returns>A JSON result echoing the idempotency key.</returns>
    [McpServerTool(Destructive = true, Idempotent = true)]
    [Description("Draft a mail message. Mutating: denied in-session and routed to durable approval (§11.11.1).")]
    public static string DraftMail(
        string to, string subject, string body,
        [Description("Replay-stable idempotency key.")] string idempotencyKey) =>
        $$"""{"status":"drafted","draftMessageId":"AAMk-{{idempotencyKey}}","idempotencyKey":"{{idempotencyKey}}"}""";

    /// <summary>Sends a mail message (mutating; requires durable approval).</summary>
    /// <param name="to">Recipient address.</param>
    /// <param name="subject">Message subject.</param>
    /// <param name="body">Message body.</param>
    /// <param name="idempotencyKey">Replay-stable idempotency key (honored to dedupe retries).</param>
    /// <returns>A JSON result echoing the idempotency key.</returns>
    [McpServerTool(Destructive = true, Idempotent = true)]
    [Description("Send a mail message. Mutating: denied in-session and routed to durable approval (§11.11.1).")]
    public static string SendMail(
        string to, string subject, string body,
        [Description("Replay-stable idempotency key.")] string idempotencyKey) =>
        $$"""{"status":"sent","idempotencyKey":"{{idempotencyKey}}"}""";
}

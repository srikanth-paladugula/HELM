// DurableAgent.Mcp.Graph — reference MCP server (spec §12).
// Read-only Microsoft Graph tools by default; write tools are mutating and accept an idempotency key.
// Attached to the Copilot CLI over stdio; enforcement is the onPreToolUse hook + tools allow-list.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();


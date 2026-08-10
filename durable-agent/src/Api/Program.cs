// DurableAgent.Api — ASP.NET Core minimal API host (spec §5, §6, §13).
// Wires App Configuration + shared infrastructure, Entra JWT auth, the Durable Task client,
// Web PubSub streaming, and the conversation / chat / approval / webhook / linking routes.

using DurableAgent.Api;

var builder = WebApplication.CreateBuilder(args);

builder.AddAgentApi();

var app = builder.Build();

app.MapAgentApi();

app.Run();

/// <summary>Exposed for integration testing via <c>WebApplicationFactory</c>.</summary>
public partial class Program;


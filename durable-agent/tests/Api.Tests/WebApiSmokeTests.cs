using System.Net;
using System.Text.Json;
using DurableAgent.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DurableAgent.Api.Tests;

/// <summary>WebApplicationFactory smoke tests for the API host (spec §21.1 — auth 401).</summary>
public sealed class WebApiSmokeTests : IClassFixture<WebApiSmokeTests.Factory>
{
    private readonly Factory _factory;

    public WebApiSmokeTests(Factory factory) => _factory = factory;

    [Fact]
    public async Task Health_IsAnonymousAndReturns200()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Conversations_WithoutToken_Returns401()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/conversations", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void HttpJson_SerializesPayloadKindAsCamelCaseString()
    {
        // The client contract expects `kind: "inline" | "blob"` (agent-ui/src/api/agentApi.ts).
        // Regression guard: the default enum-as-number serialization made every message body render
        // as its content-type placeholder (e.g. "[text/plain]") in the UI.
        var options = _factory.Services
            .GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()
            .Value.SerializerOptions;

        var body = new PayloadRef { Kind = PayloadKind.Inline, Inline = "HELM", ContentType = "text/plain" };
        var json = JsonSerializer.Serialize(body, options);

        Assert.Contains("\"kind\":\"inline\"", json, StringComparison.Ordinal);
        Assert.Contains("\"inline\":\"HELM\"", json, StringComparison.Ordinal);
    }

    /// <summary>Boots the API in a Testing environment with dummy endpoints (no real Azure calls).</summary>
    public sealed class Factory : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureHostConfiguration(config =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Dts:Endpoint"] = "dummy.westus2.durabletask.io",
                    ["Dts:TaskHub"] = "test-hub",
                    // A syntactically valid Cosmos endpoint + emulator key so the shared CosmosClient
                    // constructs at host start (no network I/O; Provision stays off).
                    ["Cosmos:Endpoint"] = "https://localhost:8081",
                    ["Cosmos:Key"] = "C2y6yDjf5/R+ob0N8A7Cgv30VRDJIWEHLM+4QDU5DE2nQ9nDuVTqobD4b8mGGyPMbIZnqyMsEcaGQy67XIw/Jw==",
                });
            });
            return base.CreateHost(builder);
        }
    }
}

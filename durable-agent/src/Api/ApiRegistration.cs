using DurableAgent.Api.Endpoints;
using DurableAgent.Api.Gdpr;
using DurableAgent.Api.Middleware;
using DurableAgent.Api.Security;
using DurableAgent.Api.Streaming;
using DurableAgent.Contracts;
using DurableAgent.Linking;
using DurableAgent.Shared.Azure;
using DurableAgent.Shared.Configuration;
using DurableAgent.Shared.DependencyInjection;
using DurableAgent.Shared.Options;
using DurableAgent.Shared.Telemetry;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.DurableTask.Client;
using Microsoft.DurableTask.Client.AzureManaged;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DurableAgent.Api;

/// <summary>Composition root for the Agent API (spec §6, §13).</summary>
public static class ApiRegistration
{
    /// <summary>
    /// Wires the API: App Configuration + shared infrastructure + telemetry, Entra JWT auth, the
    /// Durable Task client (to start/raise), Web PubSub streaming, ownership + webhook verification,
    /// the linking services, and correlation.
    /// </summary>
    /// <param name="builder">The web application builder.</param>
    public static void AddAgentApi(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var config = builder.Configuration;
        var env = builder.Environment.EnvironmentName;

        var credential = BuildCredential(config, env);
        config.AddAgentAppConfiguration(credential, env);

        builder.Services.AddAgentShared(config, env);
        builder.Services.AddAgentTelemetry(config);

        // Serialize enums as camelCase strings so response DTOs (e.g. PayloadRef.Kind) match the
        // client contract: the UI expects `kind: "inline" | "blob"`, not the numeric default.
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(
                new System.Text.Json.Serialization.JsonStringEnumConverter(
                    System.Text.Json.JsonNamingPolicy.CamelCase)));

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.Authority = config[ConfigKeys.EntraAuthority];
                options.Audience = config[ConfigKeys.EntraAudience];
                options.TokenValidationParameters.ValidateIssuer = true;
            });
        builder.Services.AddAuthorization();
        builder.Services.AddCors(options =>
        {
            options.AddPolicy("Client", policy =>
                policy.WithOrigins(
                        "http://localhost:5173",
                        "http://127.0.0.1:5173",
                        "http://localhost:4173",
                        "http://127.0.0.1:4173")
                    .AllowAnyHeader()
                    .AllowAnyMethod());
        });

        var endpoint = config[ConfigKeys.DtsEndpoint] ?? string.Empty;
        var taskHub = config[ConfigKeys.DtsTaskHub] ?? string.Empty;
        var dtsConnectionString = config[ConfigKeys.DtsConnectionString];
        builder.Services.AddDurableTaskClient(client =>
        {
            if (!string.IsNullOrWhiteSpace(dtsConnectionString))
            {
                client.UseDurableTaskScheduler(dtsConnectionString);
            }
            else
            {
                client.UseDurableTaskScheduler(endpoint, taskHub, credential);
            }
        });

        builder.Services.AddSingleton<IWebPubSubPublisher, WebPubSubPublisher>();
        builder.Services.AddSingleton<OwnershipService>();
        builder.Services.AddSingleton<WebhookVerifier>();
        builder.Services.AddSingleton<CorrelationMiddleware>();
        builder.Services.AddSingleton<RateLimitMiddleware>();
        builder.Services.AddSingleton<WebhookCircuitBreaker>();
        builder.Services.AddSingleton<IInstanceTerminator, DurableInstanceTerminator>();
        builder.Services.AddSingleton<IAppInsightsPurger, LoggingAppInsightsPurger>();
        builder.Services.AddSingleton<GdprPurgeService>();
        builder.Services.AddLinking();
    }

    /// <summary>Maps the API routes and request pipeline.</summary>
    /// <param name="app">The web application.</param>
    public static void MapAgentApi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseAuthentication();
        app.UseAuthorization();
        app.UseCors("Client");
        app.UseMiddleware<CorrelationMiddleware>();
        app.UseMiddleware<RateLimitMiddleware>();

        app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
        app.MapConversations();
        app.MapChat();
        app.MapEvents();
        app.MapLinking();
    }

    private static Azure.Core.TokenCredential BuildCredential(ConfigurationManager config, string environmentName)
    {
        var azure = new AzureOptions();
        config.GetSection(AzureOptions.Section).Bind(azure);
        return new AzureCredentialFactory(Options.Create(azure), environmentName).Credential;
    }
}

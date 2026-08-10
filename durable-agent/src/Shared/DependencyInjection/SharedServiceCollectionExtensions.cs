using System.Text.Json;
using Azure.Core;
using DurableAgent.Shared.Azure;
using DurableAgent.Shared.Blobs;
using DurableAgent.Shared.Cosmos;
using DurableAgent.Shared.Http;
using DurableAgent.Shared.Options;
using DurableAgent.Shared.Payloads;
using DurableAgent.Shared.Secrets;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.DependencyInjection;

/// <summary>Composition root for the cross-cutting <c>Shared</c> infrastructure (spec §14, §15.1).</summary>
public static class SharedServiceCollectionExtensions
{
    /// <summary>
    /// Binds all §18 option sections and registers the shared credential, secret provider, payload
    /// store, artifact store, and the Cosmos conversation/transcript stores. All Azure clients use
    /// the single shared <see cref="TokenCredential"/> (§3.6).
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="config">The application configuration.</param>
    /// <param name="environmentName">The host environment name (selects the credential, §3.6).</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddAgentShared(
        this IServiceCollection services,
        IConfiguration config,
        string environmentName)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);

        BindOptions(services, config);

        services.AddSingleton(sp => new AzureCredentialFactory(sp.GetRequiredService<IOptions<AzureOptions>>(), environmentName));
        services.AddSingleton(sp => sp.GetRequiredService<AzureCredentialFactory>().Credential);
        services.TryAddSingleton(TimeProvider.System);
        services.AddMemoryCache();
        services.AddSingleton<Telemetry.AgentMetrics>();
        services.AddSingleton<Concurrency.PerUserConcurrencyLimiter>();

        services.AddSingleton<ISecretProvider, KeyVaultSecretProvider>();
        services.AddSingleton<ISecretWriter, KeyVaultSecretWriter>();
        services.AddSingleton<Approvals.IApprovalTokenIssuer, Approvals.ApprovalTokenService>();
        services.AddSingleton<IPayloadStore, PayloadStore>();
        services.AddSingleton<IBlobStore, BlobStore>();

        // GitHub token endpoint (typed, resilient) + refresher (§7.2/§7.3) — used by both the linking
        // web-flow (Api) and the worker turn/refresh path.
        services.AddHttpClient<Tokens.IGitHubTokenEndpoint, Tokens.HttpGitHubTokenEndpoint>().AddAgentResilience();
        services.AddTransient<Tokens.IGitHubTokenRefresher, Tokens.GitHubTokenRefresher>();

        services.AddSingleton(BuildCosmosClient);
        services.AddSingleton<IConversationStore, CosmosConversationStore>();
        services.AddSingleton<ITranscriptStore, CosmosTranscriptStore>();
        services.AddSingleton<IWebhookNonceStore, CosmosWebhookNonceStore>();
        services.AddSingleton<IMessageDeduplicationStore, CosmosMessageDeduplicationStore>();
        services.AddSingleton<IProgressStore, CosmosProgressStore>();

        // Local dev / emulator: create the Cosmos database + containers on startup (no-op in prod).
        services.AddHostedService<CosmosBootstrapper>();

        // NOTE: ITokenBroker (TokenBroker) is registered by the Worker/Linking hosts once the
        // ITokenLeaseGate + IGitHubTokenRefresher hooks exist (Phases 3/7).
        return services;
    }

    private static void BindOptions(IServiceCollection services, IConfiguration config)
    {
        services.Configure<AzureOptions>(config.GetSection(AzureOptions.Section));
        services.Configure<DtsOptions>(config.GetSection(DtsOptions.Section));
        services.Configure<PayloadOptions>(config.GetSection(PayloadOptions.Section));
        services.Configure<BlobOptions>(config.GetSection(BlobOptions.Section));
        services.Configure<SecretsOptions>(config.GetSection(SecretsOptions.Section));
        services.Configure<CosmosOptions>(config.GetSection(CosmosOptions.Section));
        services.Configure<HttpOptions>(config.GetSection(HttpOptions.Section));
        services.Configure<TelemetryOptions>(config.GetSection(TelemetryOptions.Section));
        services.Configure<AppInsightsOptions>(config.GetSection(AppInsightsOptions.Section));
        services.Configure<KeyVaultOptions>(config.GetSection(KeyVaultOptions.Section));
        services.Configure<AppConfigOptions>(config.GetSection(AppConfigOptions.Section));
        services.Configure<LimitsOptions>(config.GetSection(LimitsOptions.Section));
        services.Configure<RateLimitOptions>(config.GetSection(RateLimitOptions.Section));
    }

    private static CosmosClient BuildCosmosClient(IServiceProvider sp)
    {
        var cosmos = sp.GetRequiredService<IOptions<CosmosOptions>>().Value;
        var serializer = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        // Local dev / emulator: the Cosmos emulator only supports key auth (not Managed Identity),
        // and serves a self-signed TLS certificate. Prefer key auth when a key is configured.
        if (!string.IsNullOrWhiteSpace(cosmos.Key))
        {
            var emulatorOptions = new CosmosClientOptions
            {
                UseSystemTextJsonSerializerWithOptions = serializer,
                ConnectionMode = ConnectionMode.Gateway,
                LimitToEndpoint = true,
            };

            if (cosmos.DisableServerCertificateValidation)
            {
                emulatorOptions.ServerCertificateCustomValidationCallback = (_, _, _) => true;
            }

            return new CosmosClient(cosmos.Endpoint, cosmos.Key, emulatorOptions);
        }

        var credential = sp.GetRequiredService<TokenCredential>();
        return new CosmosClient(
            cosmos.Endpoint,
            credential,
            new CosmosClientOptions
            {
                UseSystemTextJsonSerializerWithOptions = serializer,
            });
    }
}

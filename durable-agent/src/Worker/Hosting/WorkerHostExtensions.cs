using DurableAgent.Contracts;
using DurableAgent.Shared.Azure;
using DurableAgent.Shared.Configuration;
using DurableAgent.Shared.DependencyInjection;
using DurableAgent.Shared.Options;
using DurableAgent.Shared.Telemetry;
using DurableAgent.Shared.Tokens;
using DurableAgent.Worker.Activities;
using DurableAgent.Worker.Entities;
using DurableAgent.Worker.Copilot;
using DurableAgent.Worker.Copilot.Acp;
using DurableAgent.Worker.Orchestrators;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Client;
using Microsoft.DurableTask.Client.AzureManaged;
using Microsoft.DurableTask.Worker;
using Microsoft.DurableTask.Worker.AzureManaged;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DurableAgent.Worker.Hosting;

/// <summary>Composition root for the Durable Task worker host (spec §8–§11, §18/§19).</summary>
public static class WorkerHostExtensions
{
    /// <summary>
    /// Wires the agent worker: App Configuration + shared infrastructure + telemetry, the Durable
    /// Task worker/client against the Durable Task Scheduler, the orchestrator/activities/entities,
    /// the activity implementations, and the worker-side seam implementations.
    /// </summary>
    /// <param name="builder">The host application builder.</param>
    public static void AddAgentWorker(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var config = builder.Configuration;
        var env = builder.Environment.EnvironmentName;

        var credential = BuildCredential(config, env);
        config.AddAgentAppConfiguration(credential, env);

        builder.Services.AddAgentShared(config, env);
        builder.Services.AddAgentTelemetry(config);
        builder.Services.AddHttpClient();

        RegisterActivities(builder.Services);
        RegisterSeams(builder.Services, CopilotCliOptions.FromConfiguration(config));
        RegisterDurableTask(builder.Services, config, credential);
    }

    private static void RegisterActivities(IServiceCollection services)
    {
        services.AddTransient<RunAgentTurn>();
        services.AddTransient<PersistTranscript>();
        services.AddTransient<NotifyApprover>();
        services.AddTransient<ExecuteApprovedAction>();
        services.AddTransient<PersistArtifact>();
        services.AddTransient<RefreshGitHubToken>();
        services.AddTransient<EmitTelemetry>();
    }

    private static void RegisterSeams(IServiceCollection services, CopilotCliOptions cli)
    {
        // Worker-local seams (real).
        services.AddSingleton<IProfileProvider, ConfigProfileProvider>();
        services.AddSingleton<ITelemetryEmitter, LoggerTelemetryEmitter>();
        services.AddSingleton<IStreamPublisher, NoOpStreamPublisher>();
        services.AddSingleton<IProgressPublisher, CosmosProgressPublisher>();

        // Durable-entity-backed gates (real, via the Durable Task client registered below).
        services.AddSingleton<IIdempotencyGate, DurableIdempotencyGate>();
        services.AddSingleton<ITokenLeaseGate, DurableTokenLeaseGate>();

        if (cli.UseAcp)
        {
            // Real inner loop against the local GitHub Copilot CLI (ACP over stdio, spec §11.2).
            services.AddSingleton(cli);
            services.AddSingleton<ICopilotClientFactory, AcpCopilotClientFactory>();
            // The CLI authenticates ambiently on the dev machine — no per-user Key Vault token fetch.
            services.AddTransient<ITokenBroker, LocalAmbientTokenBroker>();
            services.AddSingleton<IControlChannelSubscriber, NoOpControlChannelSubscriber>();
            services.AddSingleton<IToolSchemaValidator, AllowAllToolSchemaValidator>();
            // Approval-path seams remain pending (not exercised by a basic turn).
            services.AddSingleton<IToolInvoker, PendingSeams.ToolInvoker>();
            services.AddSingleton<IApprovalNotificationSender, PendingSeams.ApprovalNotificationSender>();
        }
        else
        {
            // Token broker (Shared) + real GitHub refresher (from AddAgentShared).
            services.AddTransient<ITokenBroker, TokenBroker>();

            // Cross-phase / deployment seams (pending — complete the DI graph, throw if invoked).
            services.AddSingleton<ICopilotClientFactory, PendingSeams.CopilotClientFactory>();
            services.AddSingleton<IToolInvoker, PendingSeams.ToolInvoker>();
            services.AddSingleton<IApprovalNotificationSender, PendingSeams.ApprovalNotificationSender>();
            services.AddSingleton<IToolSchemaValidator, PendingSeams.ToolSchemaValidator>();
            services.AddSingleton<IControlChannelSubscriber, PendingSeams.ControlChannelSubscriber>();
        }
        // IApprovalTokenIssuer is registered by AddAgentShared (real ApprovalTokenService, §7.4).
    }

    private static void RegisterDurableTask(IServiceCollection services, IConfiguration config, Azure.Core.TokenCredential credential)
    {
        var endpoint = config[ConfigKeys.DtsEndpoint] ?? string.Empty;
        var taskHub = config[ConfigKeys.DtsTaskHub] ?? string.Empty;
        var connectionString = config[ConfigKeys.DtsConnectionString];

        services.AddDurableTaskWorker(worker =>
        {
            worker.AddTasks(registry =>
            {
                registry.AddOrchestrator<AgentOrchestrator_v1>();
                registry.AddActivity<RunAgentTurnActivity>();
                registry.AddActivity<PersistTranscriptActivity>();
                registry.AddActivity<NotifyApproverActivity>();
                registry.AddActivity<ExecuteApprovedActionActivity>();
                registry.AddEntity<ConversationStateEntity>();
                registry.AddEntity<TokenLeaseEntity>();
                registry.AddEntity<IdempotencyEntity>();
                registry.AddEntity<ApprovalRegistryEntity>();
            });
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                worker.UseDurableTaskScheduler(connectionString);
            }
            else
            {
                worker.UseDurableTaskScheduler(endpoint, taskHub, credential);
            }
        });

        // The client is used by the entity-backed idempotency/token-lease gates (spec §9.2/§9.3).
        services.AddDurableTaskClient(client =>
        {
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                client.UseDurableTaskScheduler(connectionString);
            }
            else
            {
                client.UseDurableTaskScheduler(endpoint, taskHub, credential);
            }
        });
    }

    private static Azure.Core.TokenCredential BuildCredential(IConfiguration config, string environmentName)
    {
        var azure = new AzureOptions();
        config.GetSection(AzureOptions.Section).Bind(azure);
        return new AzureCredentialFactory(Options.Create(azure), environmentName).Credential;
    }
}

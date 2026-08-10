using Azure.Monitor.OpenTelemetry.Exporter;
using DurableAgent.Shared.Correlation;
using DurableAgent.Shared.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace DurableAgent.Shared.Telemetry;

/// <summary>Well-known ActivitySource / meter names for the agent (spec §15.5).</summary>
public static class AgentTelemetry
{
    /// <summary>The Durable Task SDK ActivitySource; emits orchestration/activity/timer spans.</summary>
    public const string DurableTaskSourceName = "Microsoft.DurableTask";

    /// <summary>
    /// The Copilot SDK ActivitySource; emits the model span and per-tool spans. Aligned with the
    /// SDK's <c>TelemetryConfig</c> in Phase 4 (§11.4).
    /// </summary>
    public const string CopilotSourceName = "GitHub.Copilot";

    /// <summary>The agent's own ActivitySource and meter name for custom spans/metrics.</summary>
    public const string AgentSourceName = "DurableAgent";
}

/// <summary>Extensions that bootstrap Azure Monitor OpenTelemetry for the agent (spec §15.5/§15.6).</summary>
public static class TelemetryExtensions
{
    /// <summary>
    /// Registers one TracerProvider spanning the Durable Task and Copilot ActivitySources plus the
    /// agent source, stamps correlation dimensions on every span, and exports traces + metrics to
    /// Application Insights via the Azure Monitor exporter.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="config">Configuration used to bind telemetry + App Insights options.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddAgentTelemetry(this IServiceCollection services, IConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);

        var telemetry = new TelemetryOptions();
        config.GetSection(TelemetryOptions.Section).Bind(telemetry);
        var appInsights = new AppInsightsOptions();
        config.GetSection(AppInsightsOptions.Section).Bind(appInsights);
        var connectionString = appInsights.ConnectionString;

        services.AddOpenTelemetry()
            .WithTracing(tracing =>
            {
                tracing.AddSource(AgentTelemetry.AgentSourceName);
                tracing.AddProcessor<CorrelationEnrichmentProcessor>();

                if (telemetry.RegisterDurableTaskSource)
                {
                    tracing.AddSource(AgentTelemetry.DurableTaskSourceName);
                }

                if (telemetry.RegisterCopilotSource)
                {
                    tracing.AddSource(AgentTelemetry.CopilotSourceName);
                }

                if (!string.IsNullOrEmpty(connectionString))
                {
                    tracing.AddAzureMonitorTraceExporter(o => o.ConnectionString = connectionString);
                }
            })
            .WithMetrics(metrics =>
            {
                metrics.AddMeter(AgentTelemetry.AgentSourceName);
                if (!string.IsNullOrEmpty(connectionString))
                {
                    metrics.AddAzureMonitorMetricExporter(o => o.ConnectionString = connectionString);
                }
            });

        return services;
    }
}

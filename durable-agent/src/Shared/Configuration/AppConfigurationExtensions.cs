using Azure.Core;
using DurableAgent.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.AzureAppConfiguration;

namespace DurableAgent.Shared.Configuration;

/// <summary>Extensions that add the Azure App Configuration provider (spec §14.8).</summary>
public static class AppConfigurationExtensions
{
    /// <summary>
    /// Adds Azure App Configuration as a configuration source when <c>AppConfig:Endpoint</c> is set.
    /// Non-secret settings only; secrets stay in Key Vault and are read on demand (§14.5). Per-env
    /// values are selected by <paramref name="environmentName"/> label, with sentinel-key refresh.
    /// </summary>
    /// <param name="builder">The configuration builder.</param>
    /// <param name="credential">The shared Azure credential (MI in prod, DefaultAzureCredential locally).</param>
    /// <param name="environmentName">The host environment name used as the App Configuration label.</param>
    /// <returns>The same configuration builder for chaining.</returns>
    public static IConfigurationBuilder AddAgentAppConfiguration(
        this IConfigurationBuilder builder,
        TokenCredential credential,
        string environmentName)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(credential);

        var endpoint = builder.Build()[ConfigKeys.AppConfigEndpoint];
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return builder;
        }

        builder.AddAzureAppConfiguration(options =>
        {
            options
                .Connect(new Uri(endpoint), credential)
                .Select(KeyFilter.Any, environmentName)
                .ConfigureRefresh(refresh => refresh.Register(ConfigKeys.AppConfigSentinel, refreshAll: true));
        });

        return builder;
    }
}

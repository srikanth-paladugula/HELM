using DurableAgent.Shared.Options;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DurableAgent.Shared.Cosmos;

/// <summary>
/// Creates the Cosmos database and containers on startup when <see cref="CosmosOptions.Provision"/>
/// is enabled (local dev / emulator). Production uses infrastructure-as-code (spec §14.7/§19), so
/// this is a no-op unless explicitly turned on.
/// </summary>
public sealed partial class CosmosBootstrapper(
    CosmosClient client,
    IOptions<CosmosOptions> options,
    ILogger<CosmosBootstrapper> logger) : IHostedService
{
    private readonly CosmosClient _client = client;
    private readonly CosmosOptions _options = options.Value;
    private readonly ILogger<CosmosBootstrapper> _logger = logger;

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.Provision)
        {
            return;
        }

        LogProvisioning(_logger, _options.Database);

        DatabaseResponse db = await _client
            .CreateDatabaseIfNotExistsAsync(_options.Database, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        await CreateContainerAsync(db.Database, _options.ConversationsContainer, "/ownerOid", cancellationToken).ConfigureAwait(false);
        await CreateContainerAsync(db.Database, _options.MessagesContainer, "/conversationId", cancellationToken).ConfigureAwait(false);
        await CreateContainerAsync(db.Database, _options.WebhookNoncesContainer, "/source", cancellationToken).ConfigureAwait(false);
        await CreateContainerAsync(db.Database, _options.DedupContainer, "/conversationId", cancellationToken).ConfigureAwait(false);
        await CreateContainerAsync(db.Database, _options.ProgressContainer, "/conversationId", cancellationToken, ttlSeconds: _options.ProgressTtlDays * 24 * 60 * 60).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static async Task CreateContainerAsync(Database database, string container, string partitionKeyPath, CancellationToken ct, int? ttlSeconds = null)
    {
        var properties = new ContainerProperties(container, partitionKeyPath);
        if (ttlSeconds is { } ttl)
        {
            properties.DefaultTimeToLive = ttl;
        }

        await database.CreateContainerIfNotExistsAsync(properties, cancellationToken: ct).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Provisioning Cosmos database '{Database}' and containers (local dev).")]
    private static partial void LogProvisioning(ILogger logger, string database);
}

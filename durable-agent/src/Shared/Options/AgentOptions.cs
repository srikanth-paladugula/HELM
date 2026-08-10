namespace DurableAgent.Shared.Options;

/// <summary>Azure credential/identity settings (spec §3.6, config section <c>Azure</c>).</summary>
public sealed class AzureOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "Azure";

    /// <summary>User-Assigned Managed Identity clientId used in production.</summary>
    public string? ManagedIdentityClientId { get; set; }
}

/// <summary>Durable Task Scheduler settings (config section <c>Dts</c>).</summary>
public sealed class DtsOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "Dts";

    /// <summary>Scheduler endpoint host.</summary>
    public string Endpoint { get; set; } = "";

    /// <summary>Task hub name.</summary>
    public string TaskHub { get; set; } = "";

    /// <summary>
    /// Full connection string (local dev / emulator). When set it takes precedence over
    /// <see cref="Endpoint"/> + Managed Identity, e.g.
    /// <c>Endpoint=http://localhost:8080;Authentication=None;TaskHub=default</c>.
    /// </summary>
    public string ConnectionString { get; set; } = "";
}

/// <summary>Payload envelope settings (spec §14.3, config section <c>Payload</c>).</summary>
public sealed class PayloadOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "Payload";

    /// <summary>Max inline size in bytes before spilling to Blob. Default 200 KB.</summary>
    public int InlineMaxBytes { get; set; } = 204_800;
}

/// <summary>Blob store settings (spec §14.3/§14.6, config section <c>Blob</c>).</summary>
public sealed class BlobOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "Blob";

    /// <summary>Blob account endpoint URI.</summary>
    public string Endpoint { get; set; } = "";

    /// <summary>
    /// Storage connection string for local dev / emulator auth (Azurite). When set, the client uses
    /// shared-key auth instead of Managed Identity — required because a <c>TokenCredential</c> cannot
    /// be used over the emulator's plain-HTTP endpoint. Leave empty in production.
    /// </summary>
    public string ConnectionString { get; set; } = "";

    /// <summary>Payload store container name.</summary>
    public string Container { get; set; } = "payloads";

    /// <summary>Business-artifact store container name (separate from payloads/audit).</summary>
    public string ArtifactsContainer { get; set; } = "artifacts";
}

/// <summary>Secret provider settings (spec §14.5, config section <c>Secrets</c>).</summary>
public sealed class SecretsOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "Secrets";

    /// <summary>In-memory cache TTL in seconds. Default 300s.</summary>
    public int CacheTtlSeconds { get; set; } = 300;
}

/// <summary>Cosmos DB conversation-store settings (spec §14.7, config section <c>Cosmos</c>).</summary>
public sealed class CosmosOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "Cosmos";

    /// <summary>Cosmos account URI.</summary>
    public string Endpoint { get; set; } = "";

    /// <summary>
    /// Account key for local dev / emulator auth. When set, the client uses key auth (Gateway mode)
    /// instead of Managed Identity. Leave empty in production.
    /// </summary>
    public string Key { get; set; } = "";

    /// <summary>Create the database + containers on startup when true (local dev / emulator).</summary>
    public bool Provision { get; set; }

    /// <summary>Accept the emulator's self-signed TLS certificate (local dev only).</summary>
    public bool DisableServerCertificateValidation { get; set; }

    /// <summary>Database name.</summary>
    public string Database { get; set; } = "agent";

    /// <summary>Conversations container name (PK <c>/ownerOid</c>).</summary>
    public string ConversationsContainer { get; set; } = "conversations";

    /// <summary>Messages container name (PK <c>/conversationId</c>).</summary>
    public string MessagesContainer { get; set; } = "messages";

    /// <summary>Transcript retention TTL in days (<c>-1</c> = no expiry).</summary>
    public int TranscriptTtlDays { get; set; } = 365;

    /// <summary>Cosmos container for webhook delivery-id nonces (TTL-enabled, §F3).</summary>
    public string WebhookNoncesContainer { get; set; } = "webhook-nonces";

    /// <summary>Cosmos container for Cosmos-backed client-message-id dedup overflow (TTL-enabled, §F6).</summary>
    public string DedupContainer { get; set; } = "message-dedup";

    /// <summary>Intra-turn progress/activity container (PK <c>/conversationId</c>, TTL-enabled, §13.2).</summary>
    public string ProgressContainer { get; set; } = "progress";

    /// <summary>Progress/activity retention TTL in days (container-level auto-expiry).</summary>
    public int ProgressTtlDays { get; set; } = 7;
}

/// <summary>Standard resilience handler tuning (spec §14.4).</summary>
public sealed class StandardResilienceOptions
{
    /// <summary>Total outbound request timeout in seconds.</summary>
    public int TotalRequestTimeoutSeconds { get; set; } = 30;

    /// <summary>Per-attempt timeout in seconds.</summary>
    public int AttemptTimeoutSeconds { get; set; } = 10;

    /// <summary>Retry max attempts (idempotent verbs only).</summary>
    public int RetryMaxAttempts { get; set; } = 3;

    /// <summary>Circuit-breaker failure ratio that trips the breaker.</summary>
    public double CircuitBreakerFailureRatio { get; set; } = 0.1;
}

/// <summary>Outbound HTTP settings (spec §14.4, config section <c>Http</c>).</summary>
public sealed class HttpOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "Http";

    /// <summary>Standard resilience handler tuning.</summary>
    public StandardResilienceOptions StandardResilience { get; set; } = new();

    /// <summary>Comma-separated outbound host allow-list.</summary>
    public string EgressAllowList { get; set; } = "";
}

/// <summary>Telemetry/observability settings (spec §15, config section <c>Telemetry</c>).</summary>
public sealed class TelemetryOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "Telemetry";

    /// <summary>OTLP/App Insights exporter endpoint.</summary>
    public string? OtlpEndpoint { get; set; }

    /// <summary>Audit blob container for tool-response bodies.</summary>
    public string AuditBlobContainer { get; set; } = "audit";

    /// <summary>Whether to write full tool bodies to the audit Blob.</summary>
    public bool CaptureToolBodies { get; set; } = true;

    /// <summary>Whether to redact secrets before emitting tool telemetry.</summary>
    public bool RedactSecrets { get; set; } = true;

    /// <summary>Add the <c>Microsoft.DurableTask</c> ActivitySource to the TracerProvider.</summary>
    public bool RegisterDurableTaskSource { get; set; } = true;

    /// <summary>Add the Copilot SDK ActivitySource to the TracerProvider.</summary>
    public bool RegisterCopilotSource { get; set; } = true;

    /// <summary>Emit and propagate W3C trace context.</summary>
    public bool DistributedTracingEnabled { get; set; } = true;

    /// <summary>Write <c>traceId</c> + tool summary to orchestration custom status.</summary>
    public bool PublishTraceIdToCustomStatus { get; set; } = true;
}

/// <summary>Application Insights settings (config section <c>AppInsights</c>).</summary>
public sealed class AppInsightsOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "AppInsights";

    /// <summary>App Insights connection string (Azure Monitor OTel target).</summary>
    public string? ConnectionString { get; set; }
}

/// <summary>Key Vault settings (spec §14.1, config section <c>KeyVault</c>).</summary>
public sealed class KeyVaultOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "KeyVault";

    /// <summary>Key Vault URI.</summary>
    public string Uri { get; set; } = "";

    /// <summary>Accept the emulator's self-signed TLS certificate (local dev only).</summary>
    public bool DisableServerCertificateValidation { get; set; }
}

/// <summary>Azure App Configuration settings (spec §14.8, config section <c>AppConfig</c>).</summary>
public sealed class AppConfigOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "AppConfig";

    /// <summary>App Configuration endpoint (the only real bootstrap env var besides environment).</summary>
    public string? Endpoint { get; set; }

    /// <summary>Sentinel key value used to trigger dynamic refresh.</summary>
    public string? Sentinel { get; set; }
}

/// <summary>
/// Per-user and per-source rate limiting for the API layer (spec §F1, config section <c>RateLimit</c>).
/// All values are configurable from Azure App Configuration (§14.8) via <c>IOptionsMonitor</c>.
/// </summary>
public sealed class RateLimitOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "RateLimit";

    /// <summary>Whether API-layer rate limiting is active.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Max authenticated API calls per user per sliding window.</summary>
    public int ApiRequestsPerWindowPerOid { get; set; } = 60;

    /// <summary>Sliding window length in seconds.</summary>
    public int WindowSeconds { get; set; } = 60;

    /// <summary>Max new conversations a single user may create within the window.</summary>
    public int MaxConversationsPerOid { get; set; } = 5;

    /// <summary>Maximum <c>POST /chat</c> message body size in bytes. Default 100 KB.</summary>
    public int MaxMessageSizeBytes { get; set; } = 102_400;

    /// <summary>Max webhook calls per source per sliding window.</summary>
    public int WebhookRequestsPerWindowPerSource { get; set; } = 100;

    /// <summary>Webhook-specific sliding window length in seconds.</summary>
    public int WebhookWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Cumulative HMAC auth failures within the current breaker window after which the source's
    /// circuit breaker trips. The count resets to zero when the cooldown period elapses.
    /// </summary>
    public int WebhookCircuitBreakerFailureThreshold { get; set; } = 10;

    /// <summary>Circuit-breaker cooldown in seconds before a tripped source is allowed again.</summary>
    public int WebhookCircuitBreakerCooldownSeconds { get; set; } = 300;

    /// <summary>Maximum inbound webhook request body size in bytes. Default 64 KB.</summary>
    public int MaxWebhookBodyBytes { get; set; } = 65_536;
}

/// <summary>Rate-limit / budget / runaway guards (Appendix C, config section <c>Limits</c>).</summary>
public sealed class LimitsOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "Limits";

    /// <summary>Max concurrent in-flight turns per user (13a).</summary>
    public int MaxConcurrentTurnsPerOid { get; set; } = 3;

    /// <summary>Max tool calls within a single turn (13b).</summary>
    public int MaxToolCallsPerTurn { get; set; } = 25;

    /// <summary>Max turns in a single conversation (13b).</summary>
    public int MaxTurnsPerConversation { get; set; } = 200;

    /// <summary>Max premium requests (cost budget) per conversation (13b).</summary>
    public int MaxPremiumRequestsPerConversation { get; set; } = 100;

    /// <summary>Max in-attempt rate-limit backoff retries per turn (13a).</summary>
    public int RateLimitMaxRetries { get; set; } = 3;
}

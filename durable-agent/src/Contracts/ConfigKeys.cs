namespace DurableAgent.Contracts;

/// <summary>
/// Every configuration key from, declared once in <c>IConfiguration</c> path form (colon-
/// separated) so there are no magic strings at call sites. Options binding,
/// <c>ISecretProvider</c> and <c>ITokenBroker</c> reference these exclusively.
/// </summary>
public static class ConfigKeys
{
    /// <summary>User-Assigned MI clientId used in prod (<c>ManagedIdentityCredential</c>); ignored locally.</summary>
    public const string AzureManagedIdentityClientId = "Azure:ManagedIdentityClientId";

    /// <summary>Azure App Configuration endpoint; the provider loads the rest of by env label.</summary>
    public const string AppConfigEndpoint = "AppConfig:Endpoint";

    /// <summary>App Configuration sentinel key that triggers dynamic <c>IOptionsMonitor</c> refresh.</summary>
    public const string AppConfigSentinel = "AppConfig:Sentinel";

    /// <summary>Durable Task Scheduler endpoint.</summary>
    public const string DtsEndpoint = "Dts:Endpoint";

    /// <summary>Durable Task Scheduler task hub name.</summary>
    public const string DtsTaskHub = "Dts:TaskHub";

    /// <summary>Durable Task Scheduler connection string (local dev / emulator; overrides endpoint + MI).</summary>
    public const string DtsConnectionString = "Dts:ConnectionString";

    /// <summary>Internal DNS host of the Copilot CLI service (affinity-aware).</summary>
    public const string CliBaseHost = "Cli:BaseHost";

    /// <summary>Copilot CLI port.</summary>
    public const string CliPort = "Cli:Port";

    /// <summary>Model used by the Copilot CLI, e.g. <c>gpt-4.1</c>.</summary>
    public const string CliModel = "Cli:Model";

    /// <summary>Idle-session cleanup timeout, set on the CLI runtime process.</summary>
    public const string CliSessionIdleTimeoutSeconds = "Cli:SessionIdleTimeoutSeconds";

    /// <summary><c>COPILOT_HOME</c> for the CLI runtime process (per-replica/tenant isolation).</summary>
    public const string CliCopilotHome = "Cli:CopilotHome";

    /// <summary>Active-session cap per CLI replica (LRU-evict beyond it).</summary>
    public const string CliMaxConcurrentSessionsPerReplica = "Cli:MaxConcurrentSessionsPerReplica";

    /// <summary>Key Vault URI.</summary>
    public const string KeyVaultUri = "KeyVault:Uri";

    /// <summary>Blob (payload store) account endpoint.</summary>
    public const string BlobEndpoint = "Blob:Endpoint";

    /// <summary>Payload store container name.</summary>
    public const string BlobContainer = "Blob:Container";

    /// <summary>Business-artifact store container name, separate from payloads/audit.</summary>
    public const string BlobArtifactsContainer = "Blob:ArtifactsContainer";

    /// <summary>Outbound HTTP total-request timeout in seconds.</summary>
    public const string HttpStandardResilienceTotalRequestTimeoutSeconds = "Http:StandardResilience:TotalRequestTimeoutSeconds";

    /// <summary>Outbound HTTP per-attempt timeout in seconds.</summary>
    public const string HttpStandardResilienceAttemptTimeoutSeconds = "Http:StandardResilience:AttemptTimeoutSeconds";

    /// <summary>Outbound HTTP retry max attempts, idempotent verbs only.</summary>
    public const string HttpStandardResilienceRetryMaxAttempts = "Http:StandardResilience:RetryMaxAttempts";

    /// <summary>Outbound HTTP circuit-breaker failure ratio.</summary>
    public const string HttpStandardResilienceCircuitBreakerFailureRatio = "Http:StandardResilience:CircuitBreakerFailureRatio";

    /// <summary>Comma-separated outbound host allow-list.</summary>
    public const string HttpEgressAllowList = "Http:EgressAllowList";

    /// <summary><c>ISecretProvider</c> in-memory cache TTL in seconds.</summary>
    public const string SecretsCacheTtlSeconds = "Secrets:CacheTtlSeconds";

    /// <summary>Enabled webhook source keys.</summary>
    public const string WebhookSources = "Webhook:Sources";

    /// <summary>Webhook timestamp/nonce replay window in seconds.</summary>
    public const string WebhookSignatureToleranceSeconds = "Webhook:SignatureToleranceSeconds";

    /// <summary>Cosmos DB account URI (MI auth).</summary>
    public const string CosmosEndpoint = "Cosmos:Endpoint";

    /// <summary>Cosmos database name.</summary>
    public const string CosmosDatabase = "Cosmos:Database";

    /// <summary>Cosmos conversations container name (PK <c>/ownerOid</c>).</summary>
    public const string CosmosConversationsContainer = "Cosmos:ConversationsContainer";

    /// <summary>Cosmos messages container name (PK <c>/conversationId</c>).</summary>
    public const string CosmosMessagesContainer = "Cosmos:MessagesContainer";

    /// <summary>Transcript message retention TTL in days (<c>-1</c> = no expiry).</summary>
    public const string CosmosTranscriptTtlDays = "Cosmos:TranscriptTtlDays";

    /// <summary>Web PubSub streaming endpoint.</summary>
    public const string WebPubSubEndpoint = "WebPubSub:Endpoint";

    /// <summary>Web PubSub hub name.</summary>
    public const string WebPubSubHub = "WebPubSub:Hub";

    /// <summary>GitHub OAuth app client id.</summary>
    public const string GitHubClientId = "GitHub:ClientId";

    /// <summary>GitHub OAuth app client secret (resolved from Key Vault).</summary>
    public const string GitHubClientSecret = "GitHub:ClientSecret";

    /// <summary>GitHub OAuth redirect URI.</summary>
    public const string GitHubRedirectUri = "GitHub:RedirectUri";

    /// <summary>Least-privilege GitHub OAuth scope list.</summary>
    public const string GitHubScopes = "GitHub:Scopes";

    /// <summary>Entra tenant authority.</summary>
    public const string EntraAuthority = "Entra:Authority";

    /// <summary>Entra API app registration id (audience).</summary>
    public const string EntraAudience = "Entra:Audience";

    /// <summary>Current orchestrator version (e.g. <c>v1</c>).</summary>
    public const string OrchestratorCurrentVersion = "Orchestrator:CurrentVersion";

    // ── Rate limiting ─────────────────────────────────────────────────────────────────────

    /// <summary>Whether per-user API rate limiting is enabled.</summary>
    public const string RateLimitEnabled = "RateLimit:Enabled";

    /// <summary>Max authenticated API calls per user per sliding window.</summary>
    public const string RateLimitApiRequestsPerWindowPerOid = "RateLimit:ApiRequestsPerWindowPerOid";

    /// <summary>Sliding window length in seconds (applies to authenticated + webhook limiters).</summary>
    public const string RateLimitWindowSeconds = "RateLimit:WindowSeconds";

    /// <summary>Max new conversations a single user may start within the window.</summary>
    public const string RateLimitMaxConversationsPerOid = "RateLimit:MaxConversationsPerOid";

    /// <summary>Maximum allowed <c>POST /chat</c> message body size in bytes.</summary>
    public const string RateLimitMaxMessageSizeBytes = "RateLimit:MaxMessageSizeBytes";

    /// <summary>Max inbound webhook calls per source per sliding window.</summary>
    public const string RateLimitWebhookRequestsPerWindowPerSource = "RateLimit:WebhookRequestsPerWindowPerSource";

    /// <summary>Webhook sliding window length in seconds.</summary>
    public const string RateLimitWebhookWindowSeconds = "RateLimit:WebhookWindowSeconds";

    /// <summary>Cumulative HMAC auth failures within the current breaker window that trip a source's circuit breaker.</summary>
    public const string RateLimitWebhookCircuitBreakerFailureThreshold = "RateLimit:WebhookCircuitBreakerFailureThreshold";

    /// <summary>Maximum inbound webhook request body size in bytes (default 64 KB).</summary>
    public const string RateLimitMaxWebhookBodyBytes = "RateLimit:MaxWebhookBodyBytes";

    // ── Cosmos extended containers ───────────────────────────────────────────────────

    /// <summary>Cosmos container for webhook delivery-id nonces (TTL-enabled).</summary>
    public const string CosmosWebhookNoncesContainer = "Cosmos:WebhookNoncesContainer";

    /// <summary>Cosmos container for Cosmos-backed client-message-id dedup overflow (TTL-enabled).</summary>
    public const string CosmosDedupContainer = "Cosmos:DedupContainer";

    /// <summary>Conversation TTL in days.</summary>
    public const string ConversationTtlDays = "Conversation:TtlDays";

    /// <summary>Max inline payload size in bytes before spilling to Blob.</summary>
    public const string PayloadInlineMaxBytes = "Payload:InlineMaxBytes";

    /// <summary>Max serialized durable entity state size in bytes.</summary>
    public const string EntityMaxStateBytes = "Entity:MaxStateBytes";

    /// <summary>Default approval SLA (timespan).</summary>
    public const string ApprovalDefaultSla = "Approval:DefaultSla";

    /// <summary>OTLP/App Insights exporter endpoint.</summary>
    public const string TelemetryOtlpEndpoint = "Telemetry:OtlpEndpoint";

    /// <summary>Audit blob container for tool-response bodies.</summary>
    public const string TelemetryAuditBlobContainer = "Telemetry:AuditBlobContainer";

    /// <summary>Whether to write full tool request/response bodies to the audit Blob.</summary>
    public const string TelemetryCaptureToolBodies = "Telemetry:CaptureToolBodies";

    /// <summary>Whether to redact secrets before emitting tool telemetry.</summary>
    public const string TelemetryRedactSecrets = "Telemetry:RedactSecrets";

    /// <summary>Enable persistent CLI sessions so checkpoints survive and resume.</summary>
    public const string CompactionInfiniteSessionsEnabled = "Compaction:InfiniteSessionsEnabled";

    /// <summary>Call <c>Compaction.Compact</c> before parking on a long approval/hand-off.</summary>
    public const string CompactionProactiveCompactBeforePark = "Compaction:ProactiveCompactBeforePark";

    /// <summary>Background auto-compaction threshold at <c>CreateSession</c> (rarely changed).</summary>
    public const string CompactionBackgroundCompactionThreshold = "Compaction:BackgroundCompactionThreshold";

    /// <summary>Add the <c>Microsoft.DurableTask</c> ActivitySource to the TracerProvider.</summary>
    public const string TelemetryRegisterDurableTaskSource = "Telemetry:RegisterDurableTaskSource";

    /// <summary>Add the Copilot SDK ActivitySource so its spans export to the same trace.</summary>
    public const string TelemetryRegisterCopilotSource = "Telemetry:RegisterCopilotSource";

    /// <summary>Emit and propagate W3C trace context (Durable Task SDK via <c>AddSource</c>).</summary>
    public const string TelemetryDistributedTracingEnabled = "Telemetry:DistributedTracingEnabled";

    /// <summary>Write <c>traceId</c> + tool summary to orchestration custom status (dashboard pivot).</summary>
    public const string TelemetryPublishTraceIdToCustomStatus = "Telemetry:PublishTraceIdToCustomStatus";

    /// <summary>App Insights connection string (Azure Monitor OTel Distro target).</summary>
    public const string AppInsightsConnectionString = "AppInsights:ConnectionString";

    /// <summary>App Insights component resource id used by Grafana panels.</summary>
    public const string AppInsightsResourceId = "AppInsights:ResourceId";

    /// <summary>Grafana stack selection (<c>azure-managed</c> or <c>oss</c>).</summary>
    public const string GrafanaStack = "Grafana:Stack";

    /// <summary>Base URL Grafana data links use to deep-link an instance into the DTS dashboard.</summary>
    public const string GrafanaDtsDashboardBaseUrl = "Grafana:DtsDashboardBaseUrl";

    /// <summary>Folder/section of <c>AgentProfile</c> definitions (base + personas).</summary>
    public const string AgentProfilesPath = "Agent:ProfilesPath";

    /// <summary>Default persona key (<c>base</c>).</summary>
    public const string AgentDefaultPersona = "Agent:DefaultPersona";

    /// <summary>Fact extraction mode: <c>Inline</c> (default) or <c>DedicatedPass</c>.</summary>
    public const string TurnFactExtractionMode = "Turn:FactExtractionMode";

    /// <summary>Checkpoint summary source: <c>SdkNative</c> or <c>EnvelopeOnly</c>.</summary>
    public const string TurnCheckpointSummarySource = "Turn:CheckpointSummarySource";

    /// <summary>Validate structured output; on failure use the malformed-envelope fallback.</summary>
    public const string TurnEnvelopeSchemaStrict = "Turn:EnvelopeSchemaStrict";

    /// <summary>Max concurrent in-flight turns per user (rate-limit guard).</summary>
    public const string LimitsMaxConcurrentTurnsPerOid = "Limits:MaxConcurrentTurnsPerOid";

    /// <summary>Max tool calls allowed within a single turn (runaway guard).</summary>
    public const string LimitsMaxToolCallsPerTurn = "Limits:MaxToolCallsPerTurn";

    /// <summary>Max turns allowed in a single conversation (runaway guard).</summary>
    public const string LimitsMaxTurnsPerConversation = "Limits:MaxTurnsPerConversation";

    /// <summary>Max premium requests (cost budget) per conversation.</summary>
    public const string LimitsMaxPremiumRequestsPerConversation = "Limits:MaxPremiumRequestsPerConversation";

    /// <summary>Max in-attempt rate-limit backoff retries for a turn.</summary>
    public const string LimitsRateLimitMaxRetries = "Limits:RateLimitMaxRetries";
}

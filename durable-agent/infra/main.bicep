// main.bicep — composition for the Durable Agent (spec §18/§19).
// Provisions identity, observability, data plane (Key Vault, Storage, Cosmos, Web PubSub, DTS),
// App Configuration (all non-secret §18 settings), networking + private endpoints, monitoring,
// Grafana, and the Container Apps environment + apps. Secrets are seeded into Key Vault separately.

targetScope = 'resourceGroup'

@description('Azure region.')
param location string = resourceGroup().location

@description('Environment name / App Configuration label.')
@allowed(['dev', 'test', 'prod'])
param environmentName string = 'dev'

@description('Short lowercase resource name prefix (storage/KV name constraints apply).')
@minLength(3)
@maxLength(11)
param namePrefix string

@description('Resource tags.')
param tags object = {
  workload: 'durable-agent'
  env: environmentName
}

@description('Entra tenant authority for the API.')
param entraAuthority string

@description('Entra API app registration audience.')
param entraAudience string

@description('GitHub OAuth app client id.')
param githubClientId string

@description('GitHub OAuth redirect URI.')
param githubRedirectUri string

@description('Least-privilege GitHub OAuth scopes.')
param githubScopes string = 'read:user'

@description('ASPNETCORE_ENVIRONMENT for the apps.')
param aspNetCoreEnvironment string = 'Production'

var taskHubName = '${environmentName}-agent-hub'

module identity 'modules/identity.bicep' = {
  name: 'identity'
  params: { location: location, namePrefix: namePrefix, tags: tags }
}

module observability 'modules/observability.bicep' = {
  name: 'observability'
  params: { location: location, namePrefix: namePrefix, tags: tags }
}

var appPrincipalIds = [identity.outputs.apiPrincipalId, identity.outputs.workerPrincipalId]

module keyvault 'modules/keyvault.bicep' = {
  name: 'keyvault'
  params: { location: location, namePrefix: namePrefix, tags: tags, secretUserPrincipalIds: appPrincipalIds }
}

module storage 'modules/storage.bicep' = {
  name: 'storage'
  params: { location: location, namePrefix: namePrefix, tags: tags, blobContributorPrincipalIds: appPrincipalIds }
}

module cosmos 'modules/cosmos.bicep' = {
  name: 'cosmos'
  params: { location: location, namePrefix: namePrefix, tags: tags, dataContributorPrincipalIds: appPrincipalIds }
}

module webpubsub 'modules/webpubsub.bicep' = {
  name: 'webpubsub'
  params: { location: location, namePrefix: namePrefix, tags: tags, serviceOwnerPrincipalIds: [identity.outputs.apiPrincipalId] }
}

module dts 'modules/dts.bicep' = {
  name: 'dts'
  params: { location: location, namePrefix: namePrefix, tags: tags, taskHubName: taskHubName, dataContributorPrincipalIds: appPrincipalIds }
}

// All non-secret §18 settings. Azure:ManagedIdentityClientId + AppConfig:Endpoint are per-app
// bootstrap env vars (set on the Container Apps), not App Configuration values.
var settings = {
  'Dts:Endpoint': dts.outputs.endpoint
  'Dts:TaskHub': dts.outputs.taskHubName
  'Cli:BaseHost': '${namePrefix}-copilot-cli'
  'Cli:Port': '4321'
  'Cli:Model': 'gpt-4.1'
  'Cli:SessionIdleTimeoutSeconds': '1800'
  'Cli:CopilotHome': '/root/.copilot'
  'Cli:MaxConcurrentSessionsPerReplica': '20'
  'KeyVault:Uri': keyvault.outputs.vaultUri
  'Blob:Endpoint': storage.outputs.blobEndpoint
  'Blob:Container': 'payloads'
  'Blob:ArtifactsContainer': 'artifacts'
  'Http:StandardResilience:TotalRequestTimeoutSeconds': '30'
  'Http:StandardResilience:AttemptTimeoutSeconds': '10'
  'Http:StandardResilience:RetryMaxAttempts': '3'
  'Http:StandardResilience:CircuitBreakerFailureRatio': '0.1'
  'Http:EgressAllowList': 'github.com,api.github.com'
  'Secrets:CacheTtlSeconds': '300'
  'Webhook:Sources': 'github'
  'Webhook:SignatureToleranceSeconds': '300'
  'Cosmos:Endpoint': cosmos.outputs.endpoint
  'Cosmos:Database': 'agent'
  'Cosmos:ConversationsContainer': 'conversations'
  'Cosmos:MessagesContainer': 'messages'
  'Cosmos:TranscriptTtlDays': '365'
  'WebPubSub:Endpoint': webpubsub.outputs.endpoint
  'WebPubSub:Hub': webpubsub.outputs.hubName
  'GitHub:ClientId': githubClientId
  'GitHub:RedirectUri': githubRedirectUri
  'GitHub:Scopes': githubScopes
  'Entra:Authority': entraAuthority
  'Entra:Audience': entraAudience
  'Orchestrator:CurrentVersion': 'v1'
  'Conversation:TtlDays': '14'
  'Payload:InlineMaxBytes': '204800'
  'Entity:MaxStateBytes': '819200'
  'Approval:DefaultSla': '3.00:00:00'
  'Telemetry:AuditBlobContainer': 'audit'
  'Telemetry:CaptureToolBodies': 'true'
  'Telemetry:RedactSecrets': 'true'
  'Telemetry:RegisterDurableTaskSource': 'true'
  'Telemetry:RegisterCopilotSource': 'true'
  'Telemetry:DistributedTracingEnabled': 'true'
  'Telemetry:PublishTraceIdToCustomStatus': 'true'
  'Compaction:InfiniteSessionsEnabled': 'true'
  'Compaction:ProactiveCompactBeforePark': 'true'
  'Compaction:BackgroundCompactionThreshold': '0.80'
  'AppInsights:ConnectionString': observability.outputs.connectionString
  'AppConfig:Sentinel': '1'
  'Agent:ProfilesPath': 'profiles'
  'Agent:DefaultPersona': 'base'
  'Turn:FactExtractionMode': 'Inline'
  'Turn:CheckpointSummarySource': 'SdkNative'
  'Turn:EnvelopeSchemaStrict': 'true'
}

module appconfig 'modules/appconfig.bicep' = {
  name: 'appconfig'
  params: {
    location: location
    namePrefix: namePrefix
    tags: tags
    label: environmentName
    settings: settings
    dataReaderPrincipalIds: appPrincipalIds
  }
}

module network 'modules/network.bicep' = {
  name: 'network'
  params: {
    location: location
    namePrefix: namePrefix
    tags: tags
    keyVaultId: keyvault.outputs.vaultId
    storageId: storage.outputs.storageId
    cosmosId: cosmos.outputs.accountId
    appConfigId: appconfig.outputs.storeId
    webPubSubId: webpubsub.outputs.webPubSubId
  }
}

module monitor 'modules/monitor.bicep' = {
  name: 'monitor'
  params: { location: location, namePrefix: namePrefix, tags: tags, workspaceId: observability.outputs.workspaceId }
}

module grafana 'modules/grafana.bicep' = {
  name: 'grafana'
  params: { location: location, namePrefix: namePrefix, tags: tags, appInsightsId: observability.outputs.appInsightsId }
}

module containerapps 'modules/containerapps.bicep' = {
  name: 'containerapps'
  params: {
    location: location
    namePrefix: namePrefix
    tags: tags
    infrastructureSubnetId: network.outputs.appsSubnetId
    workspaceId: observability.outputs.workspaceId
    apiIdentityId: identity.outputs.apiIdentityId
    apiClientId: identity.outputs.apiClientId
    workerIdentityId: identity.outputs.workerIdentityId
    workerClientId: identity.outputs.workerClientId
    appConfigEndpoint: appconfig.outputs.endpoint
    aspNetCoreEnvironment: aspNetCoreEnvironment
  }
}

@description('App Configuration endpoint (the AppConfig:Endpoint bootstrap value).')
output appConfigEndpoint string = appconfig.outputs.endpoint

@description('Key Vault URI.')
output keyVaultUri string = keyvault.outputs.vaultUri

@description('Durable Task Scheduler endpoint.')
output dtsEndpoint string = dts.outputs.endpoint

@description('Agent API FQDN.')
output apiFqdn string = containerapps.outputs.apiFqdn

@description('Grafana endpoint.')
output grafanaEndpoint string = grafana.outputs.endpoint

@description('API UAMI principal id.')
output apiPrincipalId string = identity.outputs.apiPrincipalId

@description('Worker UAMI principal id.')
output workerPrincipalId string = identity.outputs.workerPrincipalId

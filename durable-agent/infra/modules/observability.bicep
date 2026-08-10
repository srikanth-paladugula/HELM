// observability.bicep — Log Analytics workspace + workspace-based Application Insights (spec §19).
// The single telemetry sink for traces/metrics/logs; queried by Grafana via the Azure Monitor data source.

@description('Azure region.')
param location string

@description('Resource name prefix.')
param namePrefix string

@description('Resource tags.')
param tags object = {}

resource workspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: '${namePrefix}-law'
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 90
    features: { enableLogAccessUsingOnlyResourcePermissions: true }
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: '${namePrefix}-ai'
  location: location
  tags: tags
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: workspace.id
    IngestionMode: 'LogAnalytics'
    publicNetworkAccessForIngestion: 'Enabled'
    publicNetworkAccessForQuery: 'Enabled'
  }
}

@description('Log Analytics workspace resource id.')
output workspaceId string = workspace.id

@description('Application Insights resource id (for Grafana panels).')
output appInsightsId string = appInsights.id

@description('Application Insights connection string.')
output connectionString string = appInsights.properties.ConnectionString

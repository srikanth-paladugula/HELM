// grafana.bicep — Azure Managed Grafana with an Azure Monitor data source over App Insights (spec §15.6/§19).
// Grants the Grafana MSI Monitor Reader on the App Insights component so panels can query it.
// The conversation dashboard (observability/grafana-dashboard-conversation.json) is imported post-deploy.

@description('Azure region.')
param location string

@description('Resource name prefix.')
param namePrefix string

@description('Resource tags.')
param tags object = {}

@description('Application Insights resource id (Monitor Reader scope).')
param appInsightsId string

var monitoringReader = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '43d0d8ad-25c7-4714-9337-8ba259a9fe05')

resource grafana 'Microsoft.Dashboard/grafana@2023-09-01' = {
  name: '${namePrefix}-grafana'
  location: location
  tags: tags
  sku: { name: 'Standard' }
  identity: { type: 'SystemAssigned' }
  properties: {
    apiKey: 'Disabled'
    publicNetworkAccess: 'Enabled'
    grafanaMajorVersion: '11'
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' existing = {
  name: last(split(appInsightsId, '/'))
}

resource readerAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(appInsightsId, grafana.id, monitoringReader)
  scope: appInsights
  properties: {
    roleDefinitionId: monitoringReader
    principalId: grafana.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

@description('Grafana resource id.')
output grafanaId string = grafana.id

@description('Grafana endpoint.')
output endpoint string = grafana.properties.endpoint

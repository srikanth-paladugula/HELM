// appconfig.bicep — Azure App Configuration store holding all non-secret §18 settings (spec §14.8/§19).
// Values are labeled per environment; secrets stay in Key Vault (no Key Vault references here, §14.1).

@description('Azure region.')
param location string

@description('Resource name prefix.')
param namePrefix string

@description('Resource tags.')
param tags object = {}

@description('Environment label (dev/test/prod).')
param label string

@description('Map of §18 setting key -> value (IConfiguration colon form).')
param settings object

@description('Principal ids granted App Configuration Data Reader.')
param dataReaderPrincipalIds array = []

var appConfigDataReader = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '516239f1-63e1-4d78-a4de-a74fb236a071')
var dollar = '$'

resource store 'Microsoft.AppConfiguration/configurationStores@2023-03-01' = {
  name: '${namePrefix}-appcs'
  location: location
  tags: tags
  sku: { name: 'standard' }
  properties: {
    disableLocalAuth: true
    publicNetworkAccess: 'Disabled'
  }
}

resource keyValues 'Microsoft.AppConfiguration/configurationStores/keyValues@2023-03-01' = [
  for setting in items(settings): {
    parent: store
    name: '${setting.key}${dollar}${label}'
    properties: {
      value: string(setting.value)
    }
  }
]

resource readerAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for pid in dataReaderPrincipalIds: {
    name: guid(store.id, pid, appConfigDataReader)
    scope: store
    properties: {
      roleDefinitionId: appConfigDataReader
      principalId: pid
      principalType: 'ServicePrincipal'
    }
  }
]

@description('App Configuration store resource id.')
output storeId string = store.id

@description('App Configuration endpoint.')
output endpoint string = store.properties.endpoint

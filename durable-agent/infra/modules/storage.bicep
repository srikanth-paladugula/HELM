// storage.bicep — Storage account: Blob containers (payloads/audit/artifacts) + Azure Files share (spec §14.2/§14.3/§19).
// Grants Storage Blob Data Contributor to the API + worker UAMIs.

@description('Azure region.')
param location string

@description('Resource name prefix.')
param namePrefix string

@description('Resource tags.')
param tags object = {}

@description('Principal ids granted Storage Blob Data Contributor.')
param blobContributorPrincipalIds array = []

var blobDataContributor = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'ba92f5b4-2d11-453d-a403-e96b0029c9fe')

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: '${namePrefix}stg'
  location: location
  tags: tags
  sku: { name: 'Standard_ZRS' }
  kind: 'StorageV2'
  properties: {
    minimumTlsVersion: 'TLS1_2'
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
    supportsHttpsTrafficOnly: true
    publicNetworkAccess: 'Disabled'
    networkAcls: { defaultAction: 'Deny', bypass: 'AzureServices' }
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource payloads 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'payloads'
}

resource audit 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'audit'
}

resource artifacts 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'artifacts'
}

resource fileService 'Microsoft.Storage/storageAccounts/fileServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource cliSessions 'Microsoft.Storage/storageAccounts/fileServices/shares@2023-05-01' = {
  parent: fileService
  name: 'copilot-session-state'
  properties: {
    accessTier: 'Premium'
    shareQuota: 100
  }
}

resource blobAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for pid in blobContributorPrincipalIds: {
    name: guid(storage.id, pid, blobDataContributor)
    scope: storage
    properties: {
      roleDefinitionId: blobDataContributor
      principalId: pid
      principalType: 'ServicePrincipal'
    }
  }
]

@description('Storage account resource id.')
output storageId string = storage.id

@description('Blob service endpoint.')
output blobEndpoint string = storage.properties.primaryEndpoints.blob

@description('File share name for the Copilot CLI session state.')
output fileShareName string = cliSessions.name

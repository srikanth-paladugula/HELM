// cosmos.bicep — Cosmos DB (NoSQL): agent DB + conversations (/ownerOid) + messages (/conversationId) (spec §14.7/§19).
// Grants the Cosmos DB Built-in Data Contributor data-plane role to the API + worker UAMIs.

@description('Azure region.')
param location string

@description('Resource name prefix.')
param namePrefix string

@description('Resource tags.')
param tags object = {}

@description('Transcript TTL in seconds (default 365 days). -1 = no expiry.')
param transcriptTtlSeconds int = 31536000

@description('Principal ids granted the Cosmos data-plane contributor role.')
param dataContributorPrincipalIds array = []

resource account 'Microsoft.DocumentDB/databaseAccounts@2024-05-15' = {
  name: '${namePrefix}-cosmos'
  location: location
  tags: tags
  kind: 'GlobalDocumentDB'
  properties: {
    databaseAccountOfferType: 'Standard'
    disableLocalAuth: true
    publicNetworkAccess: 'Disabled'
    consistencyPolicy: { defaultConsistencyLevel: 'Session' }
    locations: [
      { locationName: location, failoverPriority: 0, isZoneRedundant: false }
    ]
  }
}

resource database 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases@2024-05-15' = {
  parent: account
  name: 'agent'
  properties: {
    resource: { id: 'agent' }
  }
}

resource conversations 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2024-05-15' = {
  parent: database
  name: 'conversations'
  properties: {
    resource: {
      id: 'conversations'
      partitionKey: { paths: ['/ownerOid'], kind: 'Hash' }
    }
    options: { autoscaleSettings: { maxThroughput: 4000 } }
  }
}

resource messages 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2024-05-15' = {
  parent: database
  name: 'messages'
  properties: {
    resource: {
      id: 'messages'
      partitionKey: { paths: ['/conversationId'], kind: 'Hash' }
      defaultTtl: transcriptTtlSeconds
    }
    options: { autoscaleSettings: { maxThroughput: 4000 } }
  }
}

// Built-in "Cosmos DB Built-in Data Contributor" data-plane role.
var dataContributorRoleId = '${account.id}/sqlRoleDefinitions/00000000-0000-0000-0000-000000000002'

resource dataAssignments 'Microsoft.DocumentDB/databaseAccounts/sqlRoleAssignments@2024-05-15' = [
  for pid in dataContributorPrincipalIds: {
    parent: account
    name: guid(account.id, pid, 'data-contributor')
    properties: {
      roleDefinitionId: dataContributorRoleId
      principalId: pid
      scope: account.id
    }
  }
]

@description('Cosmos account resource id.')
output accountId string = account.id

@description('Cosmos account document endpoint.')
output endpoint string = account.properties.documentEndpoint

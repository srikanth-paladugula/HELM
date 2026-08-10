// webpubsub.bicep — Web PubSub hub for token streaming (spec §13/§19).
// Grants Web PubSub Service Owner to the API UAMI (publish + negotiate).

@description('Azure region.')
param location string

@description('Resource name prefix.')
param namePrefix string

@description('Resource tags.')
param tags object = {}

@description('Principal ids granted Web PubSub Service Owner.')
param serviceOwnerPrincipalIds array = []

var webPubSubServiceOwner = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '12cf5a90-567b-43ae-8102-96cf46c7d9b4')

resource webPubSub 'Microsoft.SignalRService/webPubSub@2024-03-01' = {
  name: '${namePrefix}-wps'
  location: location
  tags: tags
  sku: { name: 'Standard_S1', capacity: 1 }
  properties: {
    publicNetworkAccess: 'Enabled'
    disableLocalAuth: true
  }
}

resource hub 'Microsoft.SignalRService/webPubSub/hubs@2024-03-01' = {
  parent: webPubSub
  name: 'agentstream'
  properties: {
    anonymousConnectPolicy: 'deny'
  }
}

resource ownerAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for pid in serviceOwnerPrincipalIds: {
    name: guid(webPubSub.id, pid, webPubSubServiceOwner)
    scope: webPubSub
    properties: {
      roleDefinitionId: webPubSubServiceOwner
      principalId: pid
      principalType: 'ServicePrincipal'
    }
  }
]

@description('Web PubSub resource id.')
output webPubSubId string = webPubSub.id

@description('Web PubSub endpoint.')
output endpoint string = 'https://${webPubSub.properties.hostName}'

@description('Web PubSub hub name.')
output hubName string = hub.name

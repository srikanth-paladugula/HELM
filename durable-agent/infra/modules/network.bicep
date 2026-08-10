// network.bicep — VNet + subnets + Private DNS zones + Private Endpoints (spec §16/§19).
// Keeps the data plane (Key Vault, Blob, Cosmos, App Configuration, Web PubSub) off the public internet.

@description('Azure region.')
param location string

@description('Resource name prefix.')
param namePrefix string

@description('Resource tags.')
param tags object = {}

@description('Key Vault resource id (private endpoint target).')
param keyVaultId string

@description('Storage account resource id (blob private endpoint target).')
param storageId string

@description('Cosmos account resource id (private endpoint target).')
param cosmosId string

@description('App Configuration store resource id (private endpoint target).')
param appConfigId string

@description('Web PubSub resource id (private endpoint target).')
param webPubSubId string

var privateDnsZoneNames = {
  keyvault: 'privatelink.vaultcore.azure.net'
  blob: 'privatelink.blob.${environment().suffixes.storage}'
  cosmos: 'privatelink.documents.azure.com'
  appconfig: 'privatelink.azconfig.io'
  webpubsub: 'privatelink.webpubsub.azure.com'
}

resource vnet 'Microsoft.Network/virtualNetworks@2023-11-01' = {
  name: '${namePrefix}-vnet'
  location: location
  tags: tags
  properties: {
    addressSpace: { addressPrefixes: ['10.20.0.0/16'] }
    subnets: [
      {
        name: 'apps'
        properties: {
          addressPrefix: '10.20.0.0/23'
          delegations: [
            { name: 'aca', properties: { serviceName: 'Microsoft.App/environments' } }
          ]
        }
      }
      {
        name: 'endpoints'
        properties: {
          addressPrefix: '10.20.2.0/24'
          privateEndpointNetworkPolicies: 'Disabled'
        }
      }
    ]
  }
}

resource dnsZones 'Microsoft.Network/privateDnsZones@2020-06-01' = [
  for zone in items(privateDnsZoneNames): {
    name: zone.value
    location: 'global'
    tags: tags
  }
]

resource dnsLinks 'Microsoft.Network/privateDnsZones/virtualNetworkLinks@2020-06-01' = [
  for (zone, i) in items(privateDnsZoneNames): {
    parent: dnsZones[i]
    name: 'link-${zone.key}'
    location: 'global'
    properties: {
      registrationEnabled: false
      virtualNetwork: { id: vnet.id }
    }
  }
]

var endpointsSubnetId = '${vnet.id}/subnets/endpoints'

var privateEndpoints = [
  { key: 'keyvault', target: keyVaultId, group: 'vault', zone: privateDnsZoneNames.keyvault }
  { key: 'blob', target: storageId, group: 'blob', zone: privateDnsZoneNames.blob }
  { key: 'cosmos', target: cosmosId, group: 'Sql', zone: privateDnsZoneNames.cosmos }
  { key: 'appconfig', target: appConfigId, group: 'configurationStores', zone: privateDnsZoneNames.appconfig }
  { key: 'webpubsub', target: webPubSubId, group: 'webpubsub', zone: privateDnsZoneNames.webpubsub }
]

resource endpoints 'Microsoft.Network/privateEndpoints@2023-11-01' = [
  for pe in privateEndpoints: {
    name: '${namePrefix}-pe-${pe.key}'
    location: location
    tags: tags
    properties: {
      subnet: { id: endpointsSubnetId }
      privateLinkServiceConnections: [
        {
          name: pe.key
          properties: {
            privateLinkServiceId: pe.target
            groupIds: [pe.group]
          }
        }
      ]
    }
  }
]

@description('VNet resource id.')
output vnetId string = vnet.id

@description('Container Apps infrastructure subnet id.')
output appsSubnetId string = '${vnet.id}/subnets/apps'

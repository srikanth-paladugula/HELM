// dts.bicep — Durable Task Scheduler (Dedicated) + task hub + data-plane RBAC (spec §18/§19).
// The scheduler is the durable backend; the API (client) and worker both get Durable Task Data Contributor.

@description('Azure region.')
param location string

@description('Resource name prefix.')
param namePrefix string

@description('Task hub name (per environment).')
param taskHubName string

@description('Resource tags.')
param tags object = {}

@description('Principal ids granted Durable Task Data Contributor.')
param dataContributorPrincipalIds array = []

@description('Durable Task Data Contributor built-in role definition id.')
param durableTaskDataContributorRoleId string = '0ad04412-c4d5-4796-b79c-f76d14c8d402'

var dtsDataContributor = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', durableTaskDataContributorRoleId)

resource scheduler 'Microsoft.DurableTask/schedulers@2024-10-01-preview' = {
  name: '${namePrefix}-dts'
  location: location
  tags: tags
  properties: {
    ipAllowlist: ['0.0.0.0/0']
    sku: { name: 'Dedicated', capacity: 1 }
  }
}

resource taskHub 'Microsoft.DurableTask/schedulers/taskHubs@2024-10-01-preview' = {
  parent: scheduler
  name: taskHubName
  properties: {}
}

resource dtsAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for pid in dataContributorPrincipalIds: {
    name: guid(scheduler.id, pid, dtsDataContributor)
    scope: scheduler
    properties: {
      roleDefinitionId: dtsDataContributor
      principalId: pid
      principalType: 'ServicePrincipal'
    }
  }
]

@description('Scheduler resource id.')
output schedulerId string = scheduler.id

@description('Scheduler gRPC endpoint.')
output endpoint string = scheduler.properties.endpoint

@description('Task hub name.')
output taskHubName string = taskHub.name

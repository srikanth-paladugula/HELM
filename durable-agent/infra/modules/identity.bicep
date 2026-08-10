// identity.bicep — User-Assigned Managed Identities for the API and worker (spec §3.6/§19).
// All §18 role assignments target these UAMIs; the same identities attach to the Container Apps.

@description('Azure region.')
param location string

@description('Resource name prefix.')
param namePrefix string

@description('Resource tags.')
param tags object = {}

resource apiIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${namePrefix}-api-uami'
  location: location
  tags: tags
}

resource workerIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${namePrefix}-worker-uami'
  location: location
  tags: tags
}

@description('API UAMI resource id.')
output apiIdentityId string = apiIdentity.id

@description('API UAMI principal id.')
output apiPrincipalId string = apiIdentity.properties.principalId

@description('API UAMI client id (used as Azure:ManagedIdentityClientId).')
output apiClientId string = apiIdentity.properties.clientId

@description('Worker UAMI resource id.')
output workerIdentityId string = workerIdentity.id

@description('Worker UAMI principal id.')
output workerPrincipalId string = workerIdentity.properties.principalId

@description('Worker UAMI client id (used as Azure:ManagedIdentityClientId).')
output workerClientId string = workerIdentity.properties.clientId

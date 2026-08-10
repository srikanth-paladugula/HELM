// keyvault.bicep — Key Vault with RBAC, soft-delete + purge protection (spec §14.1/§19).
// Grants Key Vault Secrets User to the API + worker UAMIs.

@description('Azure region.')
param location string

@description('Resource name prefix.')
param namePrefix string

@description('Resource tags.')
param tags object = {}

@description('Principal ids granted Key Vault Secrets User.')
param secretUserPrincipalIds array = []

var keyVaultSecretsUser = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '4633458b-17de-408a-b874-0445c86b69e6')

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: '${namePrefix}kv'
  location: location
  tags: tags
  properties: {
    sku: { family: 'A', name: 'standard' }
    tenantId: tenant().tenantId
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 90
    enablePurgeProtection: true
    publicNetworkAccess: 'Disabled'
    networkAcls: { defaultAction: 'Deny', bypass: 'AzureServices' }
  }
}

resource secretsUserAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for pid in secretUserPrincipalIds: {
    name: guid(vault.id, pid, keyVaultSecretsUser)
    scope: vault
    properties: {
      roleDefinitionId: keyVaultSecretsUser
      principalId: pid
      principalType: 'ServicePrincipal'
    }
  }
]

@description('Key Vault resource id.')
output vaultId string = vault.id

@description('Key Vault URI.')
output vaultUri string = vault.properties.vaultUri

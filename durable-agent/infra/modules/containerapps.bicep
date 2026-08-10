// containerapps.bicep — Container Apps environment + agent-api / agent-worker / copilot-cli / mcp-graph (spec §11.1/§19).

@description('Azure region.')
param location string

@description('Resource name prefix.')
param namePrefix string

@description('Resource tags.')
param tags object = {}

@description('Infrastructure subnet id (VNet-integrated).')
param infrastructureSubnetId string

@description('Log Analytics workspace resource id.')
param workspaceId string

@description('API UAMI resource id.')
param apiIdentityId string

@description('API UAMI client id.')
param apiClientId string

@description('Worker UAMI resource id.')
param workerIdentityId string

@description('Worker UAMI client id.')
param workerClientId string

@description('App Configuration endpoint (bootstrap env var).')
param appConfigEndpoint string

@description('ASPNETCORE_ENVIRONMENT value.')
param aspNetCoreEnvironment string = 'Production'

@description('Container image for agent-api.')
param apiImage string = 'mcr.microsoft.com/k8se/quickstart:latest'

@description('Container image for agent-worker.')
param workerImage string = 'mcr.microsoft.com/k8se/quickstart:latest'

@description('Container image for copilot-cli (built from GitHub releases; pin COPILOT_VERSION).')
param copilotCliImage string = 'mcr.microsoft.com/k8se/quickstart:latest'

@description('Container image for mcp-graph.')
param mcpGraphImage string = 'mcr.microsoft.com/k8se/quickstart:latest'

resource law 'Microsoft.OperationalInsights/workspaces@2023-09-01' existing = {
  name: last(split(workspaceId, '/'))
}

resource env 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: '${namePrefix}-cae'
  location: location
  tags: tags
  properties: {
    vnetConfiguration: {
      infrastructureSubnetId: infrastructureSubnetId
      internal: false
    }
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: law.properties.customerId
        sharedKey: law.listKeys().primarySharedKey
      }
    }
  }
}

var bootstrapEnv = [
  { name: 'AppConfig__Endpoint', value: appConfigEndpoint }
  { name: 'ASPNETCORE_ENVIRONMENT', value: aspNetCoreEnvironment }
]

resource apiApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${namePrefix}-agent-api'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${apiIdentityId}': {} }
  }
  properties: {
    managedEnvironmentId: env.id
    configuration: {
      ingress: { external: true, targetPort: 8080, transport: 'auto' }
    }
    template: {
      containers: [
        {
          name: 'agent-api'
          image: apiImage
          resources: { cpu: json('1.0'), memory: '2Gi' }
          env: concat(bootstrapEnv, [{ name: 'Azure__ManagedIdentityClientId', value: apiClientId }])
        }
      ]
      scale: { minReplicas: 1, maxReplicas: 10 }
    }
  }
}

resource workerApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${namePrefix}-agent-worker'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${workerIdentityId}': {} }
  }
  properties: {
    managedEnvironmentId: env.id
    configuration: {}
    template: {
      containers: [
        {
          name: 'agent-worker'
          image: workerImage
          resources: { cpu: json('1.0'), memory: '2Gi' }
          env: concat(bootstrapEnv, [{ name: 'Azure__ManagedIdentityClientId', value: workerClientId }])
        }
      ]
      scale: { minReplicas: 1, maxReplicas: 20 }
    }
  }
}

resource copilotCliApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${namePrefix}-copilot-cli'
  location: location
  tags: tags
  properties: {
    managedEnvironmentId: env.id
    configuration: {
      ingress: { external: false, targetPort: 4321, transport: 'tcp' }
    }
    template: {
      containers: [
        {
          name: 'copilot-cli'
          image: copilotCliImage
          resources: { cpu: json('2.0'), memory: '4Gi' }
          env: [
            { name: 'COPILOT_HOME', value: '/root/.copilot' }
            { name: 'SessionIdleTimeoutSeconds', value: '1800' }
          ]
        }
      ]
      scale: { minReplicas: 2, maxReplicas: 10 }
    }
  }
}

resource mcpGraphApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${namePrefix}-mcp-graph'
  location: location
  tags: tags
  properties: {
    managedEnvironmentId: env.id
    configuration: {
      ingress: { external: false, targetPort: 8080, transport: 'auto' }
    }
    template: {
      containers: [
        {
          name: 'mcp-graph'
          image: mcpGraphImage
          resources: { cpu: json('0.5'), memory: '1Gi' }
        }
      ]
      scale: { minReplicas: 1, maxReplicas: 5 }
    }
  }
}

@description('Container Apps environment resource id.')
output environmentId string = env.id

@description('agent-api FQDN.')
output apiFqdn string = apiApp.properties.configuration.ingress.fqdn

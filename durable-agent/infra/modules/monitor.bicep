// monitor.bicep — Alert rules over the observability workspace (spec §15.3/§19).

@description('Azure region.')
param location string

@description('Resource name prefix.')
param namePrefix string

@description('Resource tags.')
param tags object = {}

@description('Log Analytics workspace resource id (alert scope).')
param workspaceId string

resource actionGroup 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: '${namePrefix}-ag'
  location: 'global'
  tags: tags
  properties: {
    groupShortName: 'agentops'
    enabled: true
  }
}

resource failedOrchestrations 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: '${namePrefix}-alert-failed-orchestrations'
  location: location
  tags: tags
  properties: {
    displayName: 'Failed orchestrations'
    severity: 2
    enabled: true
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    scopes: [workspaceId]
    criteria: {
      allOf: [
        {
          query: 'AppExceptions | where Properties.category == "orchestration" | summarize count()'
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: { numberOfEvaluationPeriods: 1, minFailingPeriodsToAlert: 1 }
        }
      ]
    }
    actions: { actionGroups: [actionGroup.id] }
  }
}

resource pendingApprovals 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: '${namePrefix}-alert-pending-approvals'
  location: location
  tags: tags
  properties: {
    displayName: 'Approvals pending beyond SLA'
    severity: 3
    enabled: true
    evaluationFrequency: 'PT15M'
    windowSize: 'PT1H'
    scopes: [workspaceId]
    criteria: {
      allOf: [
        {
          query: 'AppEvents | where Name == "ApprovalPending" | summarize count()'
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: { numberOfEvaluationPeriods: 1, minFailingPeriodsToAlert: 1 }
        }
      ]
    }
    actions: { actionGroups: [actionGroup.id] }
  }
}

@description('Action group resource id.')
output actionGroupId string = actionGroup.id

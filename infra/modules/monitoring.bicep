param location string

@minLength(1)
param namePrefix string

@minLength(1)
param alertEmail string

param tags object

resource workspace 'Microsoft.OperationalInsights/workspaces@2026-03-01' = {
  name: '${namePrefix}-logs'
  location: location
  tags: tags
  properties: {
    retentionInDays: 30
    sku: {
      name: 'PerGB2018'
    }
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: '${namePrefix}-insights'
  location: location
  kind: 'web'
  tags: tags
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: workspace.id
  }
}

resource actionGroup 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: '${namePrefix}-alerts'
  location: 'global'
  tags: tags
  properties: {
    enabled: true
    groupShortName: 'rentalmgr'
    emailReceivers: [
      {
        name: 'alertEmail'
        emailAddress: alertEmail
        useCommonAlertSchema: true
      }
    ]
  }
}

resource http5xxAlert 'Microsoft.Insights/scheduledQueryRules@2026-03-01' = {
  name: '${namePrefix}-http-5xx'
  location: location
  kind: 'LogAlert'
  tags: tags
  properties: {
    displayName: '${namePrefix} - more than 5 HTTP 5xx responses in 5 minutes'
    description: 'Fires when the Application Insights request log contains more than five HTTP 5xx responses in five minutes.'
    enabled: true
    evaluationFrequency: 'PT5M'
    windowSize: 'PT5M'
    severity: 2
    autoMitigate: true
    scopes: [
      appInsights.id
    ]
    criteria: {
      allOf: [
        {
          query: '''requests
| where timestamp >= ago(5m)
| where toint(resultCode) >= 500 and toint(resultCode) < 600
| summarize failedRequests = count()'''
          metricMeasureColumn: 'failedRequests'
          timeAggregation: 'Total'
          operator: 'GreaterThan'
          threshold: 5
          criterionType: 'StaticThresholdCriterion'
        }
      ]
    }
    actions: {
      actionGroups: [
        actionGroup.id
      ]
    }
  }
}

// TODO(Z5): Add a readiness-failure alert after the first Container Apps deploy reveals its log table and columns.

output workspaceName string = workspace.name
output workspaceId string = workspace.id
output appInsightsConnectionString string = appInsights.properties.ConnectionString

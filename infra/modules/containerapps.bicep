param location string
param envName string
param appName string
param jobName string
param workspaceName string
param identityId string
param image string
param keyVaultUri string
param appInsightsConnectionString string
param aspnetEnvironment string
param swaggerEnabled bool
param minReplicas int = 1
param seedAdminEmail string
param tags object

resource workspace 'Microsoft.OperationalInsights/workspaces@2026-03-01' existing = {
  name: workspaceName
}

resource managedEnvironment 'Microsoft.App/managedEnvironments@2026-07-01' = {
  name: envName
  location: location
  tags: tags
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: workspace.properties.customerId
        sharedKey: workspace.listKeys().primarySharedKey
      }
    }
  }
}

// W5 manages production traffic; infrastructure redeploys must not change the image.
resource api 'Microsoft.App/containerApps@2026-07-01' = {
  name: appName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identityId}': {}
    }
  }
  tags: tags
  properties: {
    managedEnvironmentId: managedEnvironment.id
    configuration: {
      activeRevisionsMode: 'Multiple'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
        traffic: [
          {
            latestRevision: true
            weight: 100
          }
        ]
      }
      secrets: [
        {
          name: 'db-connection'
          keyVaultUrl: '${keyVaultUri}secrets/db-connection'
          identity: identityId
        }
        {
          name: 'jwt-key'
          keyVaultUrl: '${keyVaultUri}secrets/jwt-key'
          identity: identityId
        }
        {
          name: 'seed-admin-password'
          keyVaultUrl: '${keyVaultUri}secrets/seed-admin-password'
          identity: identityId
        }
      ]
    }
    template: {
      containers: [
        {
          name: appName
          image: image
          resources: {
            cpu: any('0.25')
            memory: '0.5Gi'
          }
          env: [
            {
              name: 'ConnectionStrings__MySql'
              secretRef: 'db-connection'
            }
            {
              name: 'Jwt__Key'
              secretRef: 'jwt-key'
            }
            {
              name: 'Seed__AdminPassword'
              secretRef: 'seed-admin-password'
            }
            {
              name: 'Jwt__Issuer'
              value: 'RentalManager'
            }
            {
              name: 'Jwt__Audience'
              value: 'RentalManagerClients'
            }
            {
              name: 'Seed__AdminEmail'
              value: seedAdminEmail
            }
            {
              name: 'Database__MigrateOnStartup'
              value: 'false'
            }
            {
              name: 'Swagger__Enabled'
              value: string(swaggerEnabled)
            }
            {
              name: 'ASPNETCORE_ENVIRONMENT'
              value: aspnetEnvironment
            }
            {
              name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
              value: appInsightsConnectionString
            }
          ]
          probes: [
            {
              type: 'Liveness'
              httpGet: {
                path: '/health/live'
                port: 8080
                scheme: 'HTTP'
              }
              initialDelaySeconds: 10
              periodSeconds: 30
              failureThreshold: 3
            }
            {
              type: 'Readiness'
              httpGet: {
                path: '/health/ready'
                port: 8080
                scheme: 'HTTP'
              }
              initialDelaySeconds: 10
              periodSeconds: 10
              failureThreshold: 3
            }
          ]
        }
      ]
      scale: {
        minReplicas: minReplicas
        maxReplicas: 1
      }
    }
  }
}

// A private GHCR package would need a ghcr-token Key Vault secret and a registries entry.
resource migrationJob 'Microsoft.App/jobs@2026-07-01' = {
  name: jobName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identityId}': {}
    }
  }
  tags: tags
  properties: {
    environmentId: managedEnvironment.id
    configuration: {
      triggerType: 'Manual'
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      replicaRetryLimit: 0
      replicaTimeout: 600
      secrets: [
        {
          name: 'migration-connection'
          keyVaultUrl: '${keyVaultUri}secrets/migration-connection'
          identity: identityId
        }
      ]
    }
    template: {
      containers: [
        {
          name: jobName
          image: image
          command: [
            '/app/efbundle'
          ]
          env: [
            {
              name: 'MIGRATION_CONNECTION'
              secretRef: 'migration-connection'
            }
          ]
          resources: {
            cpu: any('0.25')
            memory: '0.5Gi'
          }
        }
      ]
    }
  }
}

output appName string = api.name
output jobName string = migrationJob.name
output fqdn string = api.properties.configuration.ingress.fqdn

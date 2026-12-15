// Deploy with:
// az deployment sub create --location <region> --template-file infra/main.bicep --parameters infra/dev.bicepparam mysqlAdminPassword=<value>

targetScope = 'subscription'

@allowed([
  'dev'
  'prod'
])
param environmentName string

param location string
param image string
param deployApps bool = false
param alertEmail string

@secure()
param mysqlAdminPassword string

param mysqlSkuName string = 'Standard_B1ms'
param mysqlSkuTier string = 'Burstable'
param minReplicas int = 1
param swaggerEnabled bool = false
param seedAdminEmail string

var namePrefix = 'rm-${environmentName}-${uniqueString(subscription().id)}'
var resourceGroupName = 'rg-rentalmanager-${environmentName}'
var keyVaultName = take(replace('${namePrefix}kv', '-', ''), 24)
var tags = {
  application: 'RentalManager'
  environment: environmentName
}

resource resourceGroup 'Microsoft.Resources/resourceGroups@2025-04-01' = {
  name: resourceGroupName
  location: location
  tags: tags
}

module monitoring './modules/monitoring.bicep' = {
  name: '${namePrefix}-monitoring'
  scope: resourceGroup
  params: {
    location: location
    namePrefix: namePrefix
    alertEmail: alertEmail
    tags: tags
  }
}

module identity './modules/identity.bicep' = {
  name: '${namePrefix}-identity'
  scope: resourceGroup
  params: {
    location: location
    name: '${namePrefix}-identity'
    tags: tags
  }
}

module keyVault './modules/keyvault.bicep' = {
  name: '${namePrefix}-keyvault'
  scope: resourceGroup
  params: {
    location: location
    name: keyVaultName
    principalId: identity.outputs.principalId
    purgeProtection: environmentName == 'prod'
    tags: tags
  }
}

module mysql './modules/mysql.bicep' = {
  name: '${namePrefix}-mysql'
  scope: resourceGroup
  params: {
    location: location
    serverName: '${namePrefix}-mysql'
    adminLogin: 'rentaladmin'
    adminPassword: mysqlAdminPassword
    skuName: mysqlSkuName
    skuTier: mysqlSkuTier
    tags: tags
  }
}

module containerApps './modules/containerapps.bicep' = if (deployApps) {
  name: '${namePrefix}-containerapps'
  scope: resourceGroup
  params: {
    location: location
    envName: '${namePrefix}-env'
    appName: '${namePrefix}-api'
    jobName: '${namePrefix}-migration'
    workspaceName: monitoring.outputs.workspaceName
    identityId: identity.outputs.id
    image: image
    keyVaultUri: keyVault.outputs.uri
    appInsightsConnectionString: monitoring.outputs.appInsightsConnectionString
    aspnetEnvironment: environmentName == 'dev' ? 'Development' : 'Production'
    swaggerEnabled: swaggerEnabled
    minReplicas: minReplicas
    seedAdminEmail: seedAdminEmail
    tags: tags
  }
}

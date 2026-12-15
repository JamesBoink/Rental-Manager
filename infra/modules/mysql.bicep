param location string
param serverName string
param adminLogin string

@secure()
param adminPassword string

param skuName string = 'Standard_B1ms'
param skuTier string = 'Burstable'
param tags object

resource mysqlServer 'Microsoft.DBforMySQL/flexibleServers@2025-12-01-preview' = {
  name: serverName
  location: location
  sku: {
    name: skuName
    tier: skuTier
  }
  tags: tags
  properties: {
    administratorLogin: adminLogin
    administratorLoginPassword: adminPassword
    version: '8.4'
    createMode: 'Default'
    backup: {
      backupRetentionDays: 7
      geoRedundantBackup: 'Disabled'
    }
    highAvailability: {
      mode: 'Disabled'
    }
    storage: {
      storageSizeGB: 20
      autoGrow: 'Enabled'
    }
    network: {
      publicNetworkAccess: 'Enabled'
    }
  }
}

resource database 'Microsoft.DBforMySQL/flexibleServers/databases@2025-12-01-preview' = {
  parent: mysqlServer
  name: 'rental_manager'
  properties: {
    charset: 'utf8mb4'
    collation: 'utf8mb4_0900_ai_ci'
  }
}

resource allowAzureServices 'Microsoft.DBforMySQL/flexibleServers/firewallRules@2025-12-01-preview' = {
  parent: mysqlServer
  name: 'AllowAzureServices'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

resource requireSecureTransport 'Microsoft.DBforMySQL/flexibleServers/configurations@2025-12-01-preview' = {
  parent: mysqlServer
  name: 'require_secure_transport'
  properties: {
    value: 'ON'
  }
}

output fqdn string = mysqlServer.properties.fullyQualifiedDomainName

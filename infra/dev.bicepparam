using './main.bicep'

param environmentName = 'dev'
param location = 'westeurope'
param image = 'ghcr.io/example/rentalmanager:latest'
param deployApps = false
param alertEmail = 'alerts@example.com'
param mysqlAdminPassword = readEnvironmentVariable('MYSQL_ADMIN_PASSWORD', '')
param mysqlSkuName = 'Standard_B1ms'
param mysqlSkuTier = 'Burstable'
param minReplicas = 0
param swaggerEnabled = true
param seedAdminEmail = 'admin@example.com'

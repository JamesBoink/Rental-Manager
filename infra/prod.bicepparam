using './main.bicep'

param environmentName = 'prod'
param location = 'westeurope'
param image = 'ghcr.io/example/rentalmanager:latest'
param deployApps = false
param alertEmail = 'alerts@example.com'
param mysqlAdminPassword = readEnvironmentVariable('MYSQL_ADMIN_PASSWORD', '')
param mysqlSkuName = 'Standard_B1ms'
param mysqlSkuTier = 'Burstable'
param minReplicas = 1
param swaggerEnabled = false
param seedAdminEmail = 'admin@example.com'

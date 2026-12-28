@description('Azure region for the SQL Server and database.')
param location string

@description('Globally unique Azure SQL Server name.')
param serverName string

@description('Azure SQL Database name.')
param databaseName string = 'goodsortdb'

@description('SQL Server administrator login.')
param adminLogin string

@secure()
@description('SQL Server administrator password.')
param adminPassword string

@description('Azure SQL Database SKU name.')
param skuName string = 'Basic'

@description('Azure SQL Database SKU tier.')
param skuTier string = 'Basic'

@description('Azure SQL Database capacity.')
param capacity int = 5

@description('Maximum database size in bytes.')
param maxSizeBytes int = 2147483648

resource sqlServer 'Microsoft.Sql/servers@2025-02-01-preview' = {
  name: serverName
  location: location
  properties: {
    version: '12.0'
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
    administratorLogin: adminLogin
    administratorLoginPassword: adminPassword
  }
}

resource allowAzureServices 'Microsoft.Sql/servers/firewallRules@2025-02-01-preview' = {
  parent: sqlServer
  name: 'AllowAllWindowsAzureIps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

resource database 'Microsoft.Sql/servers/databases@2025-02-01-preview' = {
  parent: sqlServer
  name: databaseName
  location: location
  sku: {
    name: skuName
    tier: skuTier
    capacity: capacity
  }
  properties: {
    maxSizeBytes: maxSizeBytes
    zoneRedundant: false
    requestedBackupStorageRedundancy: 'Local'
  }
}

output sqlServerFqdn string = sqlServer.properties.fullyQualifiedDomainName
output databaseName string = database.name

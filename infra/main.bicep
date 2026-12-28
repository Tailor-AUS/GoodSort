@description('Azure region for core compute, registry, Key Vault, observability, SQL, and OpenAI.')
@allowed([
  'australiaeast'
  'australiasoutheast'
])
param location string = 'australiaeast'

@description('Control-plane region for Azure Static Web Apps (SWA has no australiaeast control plane; static assets serve via global CDN POPs in Australia).')
@allowed([
  'eastasia'
  'eastus2'
  'westus2'
  'centralus'
  'westeurope'
])
param swaLocation string = 'eastasia'

@description('Deployment environment name.')
@allowed([
  'prod'
  'staging'
  'dev'
])
param environmentName string = 'prod'

@description('Short lowercase prefix used to derive deterministic Azure resource names.')
@minLength(3)
@maxLength(16)
param namePrefix string = 'goodsort'

@description('Container image reference for the API and migration job. Required so redeployments never revert a live api:<sha> image back to a placeholder.')
param containerImage string

@description('Minimum number of running API replicas.')
@minValue(0)
@maxValue(10)
param minReplicas int = 1

@description('Maximum number of running API replicas.')
@minValue(1)
@maxValue(30)
param maxReplicas int = 10

@description('Admin seed and operations alert inbox address.')
param opsAlertEmail string = 'hello@thegoodsort.org'

@description('Verified sender email address linked to Azure Communication Services.')
param acsSenderEmail string = 'DoNotReply@thegoodsort.org'

@description('Azure OpenAI deployment name.')
param openAiDeploymentName string = 'gpt-4.1-mini'

@description('Azure OpenAI model version for the primary deployment.')
param openAiModelVersion string = '2025-04-14'

@description('Azure OpenAI deployment capacity in thousands of tokens per minute.')
@minValue(1)
param openAiCapacity int = 50

@description('Optional Key Vault secret URI pointing at an existing australiaeast Azure SQL connection string.')
param existingSqlConnectionStringSecretUri string = ''

@description('Create RBAC role assignments (requires Owner or User Access Administrator; leave false for Contributor service principals).')
param deployRoleAssignments bool = false

@description('Deploy Azure SQL Server and goodsortdb database (leave false when reusing existing australiaeast goodsort-prod-sql).')
param deploySql bool = false

@description('Deploy Azure OpenAI resource and model deployment (leave false when reusing existing australiaeast oai-goodsort-prod).')
param deployOpenAi bool = false

@description('Deploy Azure Communication Services (leave false when reusing existing goodsort-comm with dataLocation Australia).')
param deployAcs bool = false

@description('Deploy Azure Static Web App (leave false until DNS cutover from existing swa-goodsort-prod).')
param deploySwa bool = false

@description('Bind thegoodsort.org and www.thegoodsort.org custom domains to the Static Web App when deploySwa is true.')
param bindSwaCustomDomains bool = false

@description('Existing verified ACS email domain resource IDs to preserve on linkedDomains when deployAcs is true.')
param acsLinkedDomainIds array = []

@description('Azure SQL administrator login name (used only when deploySql is true).')
param sqlAdminLogin string = 'goodsortadmin'

@secure()
@description('Azure SQL administrator password (required only when deploySql is true).')
param sqlAdminPassword string = ''

@description('Azure SQL database SKU name (used only when deploySql is true).')
param sqlSkuName string = 'Basic'

@description('Azure SQL database SKU tier (used only when deploySql is true).')
param sqlSkuTier string = 'Basic'

@description('Azure SQL database DTU/vCore capacity (used only when deploySql is true).')
param sqlCapacity int = 5

@description('Azure SQL database maximum size in bytes (used only when deploySql is true).')
param sqlMaxSizeBytes int = 2147483648

@description('Enable Key Vault secret references on the Container App once secrets are populated.')
param useKeyVaultSecrets bool = false

@description('Azure OpenAI endpoint URL wired into the Container App.')
param openAiEndpoint string = ''

@description('Optional PACT/SOVRGN OpenAI-compatible vision endpoint URL.')
param pactVisionUrl string = ''

@description('Model alias used when pactVisionUrl is configured.')
param pactVisionModel string = 'tailor-fast'

@description('Enable automated recovery email sending (defaults to false, fail-closed).')
@allowed([
  'true'
  'false'
])
param recoveryEmailEnabled string = 'false'

@description('Require manual admin approval before newly signed-up runners can claim runs.')
@allowed([
  'true'
  'false'
])
param runnerRequireApproval string = 'false'

@description('Vision gateway per-call timeout in seconds (clamped 3..60 by VisionService).')
@minValue(3)
@maxValue(60)
param visionTimeoutSeconds int = 15

var suffix = uniqueString(resourceGroup().id, namePrefix, environmentName)
var acrName = take('acr${namePrefix}${environmentName}${suffix}', 50)
var kvSuffix = take(suffix, 6)
var rawKvLabel = take('${namePrefix}-${environmentName}', 14)
var kvLabel = endsWith(rawKvLabel, '-') ? take(rawKvLabel, length(rawKvLabel) - 1) : rawKvLabel
var keyVaultName = 'kv-${kvLabel}-${kvSuffix}'
var openAiAccountName = take('oai-${namePrefix}-${environmentName}-${suffix}', 64)
var sqlServerName = take('sql-${namePrefix}-${environmentName}-${suffix}', 63)
var acsName = take('acs-${namePrefix}-${environmentName}-${suffix}', 63)
var swaName = take('swa-${namePrefix}-${environmentName}-${suffix}', 40)
var managedIdentityName = 'mi-${namePrefix}-${environmentName}'

resource managedIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: managedIdentityName
  location: location
}

module acr 'modules/acr.bicep' = {
  name: 'acr'
  params: {
    location: location
    acrName: acrName
    pullPrincipalId: managedIdentity.properties.principalId
    deployRoleAssignments: deployRoleAssignments
  }
}

module keyVault 'modules/keyvault.bicep' = {
  name: 'keyvault'
  params: {
    location: location
    keyVaultName: keyVaultName
    readerPrincipalId: managedIdentity.properties.principalId
    deployRoleAssignments: deployRoleAssignments
  }
}

module openAi 'modules/openai.bicep' = if (deployOpenAi) {
  name: 'openai'
  params: {
    location: location
    accountName: openAiAccountName
    deploymentName: openAiDeploymentName
    modelVersion: openAiModelVersion
    capacity: openAiCapacity
  }
}

module sql 'modules/sql.bicep' = if (deploySql) {
  name: 'sql'
  params: {
    location: location
    serverName: sqlServerName
    databaseName: '${namePrefix}db'
    adminLogin: sqlAdminLogin
    adminPassword: sqlAdminPassword
    skuName: sqlSkuName
    skuTier: sqlSkuTier
    capacity: sqlCapacity
    maxSizeBytes: sqlMaxSizeBytes
  }
}

module acs 'modules/acs.bicep' = if (deployAcs) {
  name: 'acs'
  params: {
    acsName: acsName
    linkedDomainIds: acsLinkedDomainIds
  }
}

module swa 'modules/static-web-app.bicep' = if (deploySwa) {
  name: 'static-web-app'
  params: {
    location: swaLocation
    swaName: swaName
    bindCustomDomains: bindSwaCustomDomains
  }
}

module containerApps 'modules/container-apps.bicep' = {
  name: 'container-apps'
  params: {
    location: location
    namePrefix: namePrefix
    environmentName: environmentName
    uniqueSuffix: suffix
    managedIdentityId: managedIdentity.id
    managedIdentityClientId: managedIdentity.properties.clientId
    acrLoginServer: acr.outputs.loginServer
    containerImage: containerImage
    minReplicas: minReplicas
    maxReplicas: maxReplicas
    keyVaultUri: keyVault.outputs.vaultUri
    useKeyVaultSecrets: useKeyVaultSecrets
    existingSqlConnectionStringSecretUri: existingSqlConnectionStringSecretUri
    opsAlertEmail: opsAlertEmail
    acsSenderEmail: acsSenderEmail
    openAiEndpoint: !empty(openAiEndpoint) ? openAiEndpoint : (deployOpenAi ? openAi!.outputs.endpoint : '')
    openAiDeploymentName: openAiDeploymentName
    pactVisionUrl: pactVisionUrl
    pactVisionModel: pactVisionModel
    recoveryEmailEnabled: recoveryEmailEnabled
    runnerRequireApproval: runnerRequireApproval
    visionTimeoutSeconds: visionTimeoutSeconds
  }
}

module alerts 'modules/alerts.bicep' = {
  name: 'alerts'
  params: {
    location: location
    opsAlertEmail: opsAlertEmail
    containerAppId: containerApps.outputs.containerAppId
    logAnalyticsWorkspaceId: containerApps.outputs.logAnalyticsWorkspaceId
  }
}

output apiFqdn string = containerApps.outputs.apiFqdn
output acrLoginServer string = acr.outputs.loginServer
output acrName string = acr.outputs.name
output keyVaultName string = keyVault.outputs.name
output keyVaultUri string = keyVault.outputs.vaultUri
output managedIdentityClientId string = managedIdentity.properties.clientId
output containerAppName string = containerApps.outputs.containerAppName
output migrateJobName string = containerApps.outputs.migrateJobName
output logAnalyticsWorkspaceId string = containerApps.outputs.logAnalyticsWorkspaceId

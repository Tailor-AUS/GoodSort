@description('Azure region for Log Analytics, Container Apps Environment, API app, and migration job.')
param location string

@description('Short lowercase prefix for resource names.')
param namePrefix string

@description('Environment name (prod, staging, dev).')
param environmentName string

@description('Deterministic suffix for globally scoped names.')
param uniqueSuffix string

@description('Resource ID of the user-assigned managed identity.')
param managedIdentityId string

@description('Client ID of the user-assigned managed identity.')
param managedIdentityClientId string

@description('Login server of the Azure Container Registry.')
param acrLoginServer string

@description('Container image reference for the API and migration job.')
param containerImage string

@description('Minimum number of API replicas.')
param minReplicas int = 1

@description('Maximum number of API replicas.')
param maxReplicas int = 10

@description('Key Vault URI hosting production secret values.')
param keyVaultUri string

@description('Wire Key Vault secret references into the Container App.')
param useKeyVaultSecrets bool = false

@description('Optional Key Vault secret URI for an existing Azure SQL connection string.')
param existingSqlConnectionStringSecretUri string = ''

@description('Admin seed and ops alert email address.')
param opsAlertEmail string = 'hello@thegoodsort.org'

@description('Verified ACS email sender address.')
param acsSenderEmail string = 'DoNotReply@thegoodsort.org'

@description('Azure OpenAI endpoint URL.')
param openAiEndpoint string = ''

@description('Azure OpenAI deployment name.')
param openAiDeploymentName string = 'gpt-4.1-mini'

@description('Optional PACT/SOVRGN vision endpoint URL.')
param pactVisionUrl string = ''

@description('PACT/SOVRGN vision model alias.')
param pactVisionModel string = 'tailor-fast'

@description('Enable automated recovery emails (defaults to false, fail-closed).')
param recoveryEmailEnabled string = 'false'

@description('Require manual admin approval before newly signed-up runners can claim runs.')
param runnerRequireApproval string = 'false'

@description('Vision gateway per-call timeout in seconds.')
param visionTimeoutSeconds int = 15

var lawName = take('law-${namePrefix}-${environmentName}-${uniqueSuffix}', 63)
var caeName = take('cae-${namePrefix}-${environmentName}-${uniqueSuffix}', 32)
var appName = 'api'
var migrateJobName = '${namePrefix}-db-migrate'

var normalizedVaultUri = endsWith(keyVaultUri, '/') ? keyVaultUri : '${keyVaultUri}/'
var sqlSecretUri = !empty(existingSqlConnectionStringSecretUri)
  ? existingSqlConnectionStringSecretUri
  : '${normalizedVaultUri}secrets/goodsortdb-connection-string'

var baseSecrets = useKeyVaultSecrets
  ? [
      {
        name: 'jwt-secret'
        keyVaultUrl: '${normalizedVaultUri}secrets/jwt-secret'
        identity: managedIdentityId
      }
      {
        name: 'goodsortdb-connection-string'
        keyVaultUrl: sqlSecretUri
        identity: managedIdentityId
      }
      {
        name: 'acs-connection-string'
        keyVaultUrl: '${normalizedVaultUri}secrets/acs-connection-string'
        identity: managedIdentityId
      }
      {
        name: 'azure-openai-key'
        keyVaultUrl: '${normalizedVaultUri}secrets/azure-openai-key'
        identity: managedIdentityId
      }
    ]
  : []

var pactSecret = useKeyVaultSecrets && !empty(pactVisionUrl)
  ? [
      {
        name: 'pact-vision-api-key'
        keyVaultUrl: '${normalizedVaultUri}secrets/pact-vision-api-key'
        identity: managedIdentityId
      }
    ]
  : []

var baseEnv = [
  {
    name: 'AZURE_CLIENT_ID'
    value: managedIdentityClientId
  }
  {
    name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED'
    value: 'true'
  }
  {
    name: 'HTTP_PORTS'
    value: '8080'
  }
  {
    name: 'ACS_EMAIL_SENDER'
    value: acsSenderEmail
  }
  {
    name: 'AZURE_OPENAI_ENDPOINT'
    value: openAiEndpoint
  }
  {
    name: 'AZURE_OPENAI_DEPLOYMENT'
    value: openAiDeploymentName
  }
  {
    name: 'ADMIN_SEED_EMAIL'
    value: opsAlertEmail
  }
  {
    name: 'OPS_ALERT_EMAIL'
    value: opsAlertEmail
  }
  {
    name: 'RECOVERY_EMAIL_ENABLED'
    value: recoveryEmailEnabled
  }
  {
    name: 'RUNNER_REQUIRE_APPROVAL'
    value: runnerRequireApproval
  }
  {
    name: 'VISION_TIMEOUT_SECONDS'
    value: string(visionTimeoutSeconds)
  }
]

var secretEnv = useKeyVaultSecrets
  ? [
      {
        name: 'JWT_SECRET'
        secretRef: 'jwt-secret'
      }
      {
        name: 'ConnectionStrings__goodsortdb'
        secretRef: 'goodsortdb-connection-string'
      }
      {
        name: 'ACS_CONNECTION_STRING'
        secretRef: 'acs-connection-string'
      }
      {
        name: 'AZURE_OPENAI_KEY'
        secretRef: 'azure-openai-key'
      }
    ]
  : []

var pactEnv = !empty(pactVisionUrl)
  ? concat(
      [
        {
          name: 'PACT_VISION_URL'
          value: pactVisionUrl
        }
        {
          name: 'PACT_VISION_MODEL'
          value: pactVisionModel
        }
      ],
      useKeyVaultSecrets
        ? [
            {
              name: 'PACT_VISION_API_KEY'
              secretRef: 'pact-vision-api-key'
            }
          ]
        : []
    )
  : []

var migrateSecrets = useKeyVaultSecrets
  ? [
      {
        name: 'sql-cs'
        keyVaultUrl: sqlSecretUri
        identity: managedIdentityId
      }
    ]
  : []

var migrateEnv = concat(
  [
    {
      name: 'ASPNETCORE_ENVIRONMENT'
      value: 'Production'
    }
    {
      name: 'GOODSORT_MIGRATE_ONLY'
      value: 'true'
    }
  ],
  useKeyVaultSecrets
    ? [
        {
          name: 'ConnectionStrings__goodsortdb'
          secretRef: 'sql-cs'
        }
      ]
    : []
)

resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2025-02-01' = {
  name: lawName
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

resource containerAppsEnv 'Microsoft.App/managedEnvironments@2025-01-01' = {
  name: caeName
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logAnalytics.properties.customerId
        sharedKey: logAnalytics.listKeys().primarySharedKey
      }
    }
    workloadProfiles: [
      {
        name: 'Consumption'
        workloadProfileType: 'Consumption'
      }
    ]
  }
}

resource apiApp 'Microsoft.App/containerApps@2025-01-01' = {
  name: appName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${managedIdentityId}': {}
    }
  }
  properties: {
    managedEnvironmentId: containerAppsEnv.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'Http'
        allowInsecure: false
        traffic: [
          {
            latestRevision: true
            weight: 100
          }
        ]
      }
      registries: [
        {
          server: acrLoginServer
          identity: managedIdentityId
        }
      ]
      secrets: concat(baseSecrets, pactSecret)
    }
    template: {
      containers: [
        {
          name: 'api'
          image: containerImage
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: concat(baseEnv, secretEnv, pactEnv)
          probes: [
            {
              type: 'Liveness'
              httpGet: {
                path: '/api/health'
                port: 8080
                scheme: 'HTTP'
              }
              initialDelaySeconds: 10
              periodSeconds: 30
              timeoutSeconds: 5
              failureThreshold: 3
            }
            {
              type: 'Readiness'
              httpGet: {
                path: '/api/health'
                port: 8080
                scheme: 'HTTP'
              }
              initialDelaySeconds: 5
              periodSeconds: 10
              timeoutSeconds: 5
              failureThreshold: 3
            }
          ]
        }
      ]
      scale: {
        minReplicas: minReplicas
        maxReplicas: maxReplicas
        cooldownPeriod: 300
        pollingInterval: 30
      }
    }
  }
}

resource migrateJob 'Microsoft.App/jobs@2025-01-01' = {
  name: migrateJobName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${managedIdentityId}': {}
    }
  }
  properties: {
    environmentId: containerAppsEnv.id
    workloadProfileName: 'Consumption'
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 300
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: [
        {
          server: acrLoginServer
          identity: managedIdentityId
        }
      ]
      secrets: migrateSecrets
    }
    template: {
      containers: [
        {
          name: migrateJobName
          image: containerImage
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: migrateEnv
        }
      ]
    }
  }
}

output containerAppId string = apiApp.id
output containerAppName string = apiApp.name
output apiFqdn string = apiApp.properties.configuration.ingress.fqdn
output migrateJobName string = migrateJob.name
output logAnalyticsWorkspaceId string = logAnalytics.id

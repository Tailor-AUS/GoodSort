@description('Azure region for the OpenAI account.')
param location string

@description('Globally unique Azure OpenAI account name.')
param accountName string

@description('Primary model deployment name.')
param deploymentName string = 'gpt-4.1-mini'

@description('Model version for the deployment.')
param modelVersion string = '2025-04-14'

@description('Deployment capacity in thousands of tokens per minute.')
@minValue(1)
param capacity int = 50

resource openAi 'Microsoft.CognitiveServices/accounts@2025-12-01' = {
  name: accountName
  location: location
  kind: 'OpenAI'
  sku: {
    name: 'S0'
  }
  properties: {
    customSubDomainName: accountName
    publicNetworkAccess: 'Enabled'
  }
}

resource deployment 'Microsoft.CognitiveServices/accounts/deployments@2025-12-01' = {
  parent: openAi
  name: deploymentName
  sku: {
    name: 'GlobalStandard'
    capacity: capacity
  }
  properties: {
    model: {
      format: 'OpenAI'
      name: deploymentName
      version: modelVersion
    }
  }
}

output endpoint string = openAi.properties.endpoint
output deploymentName string = deployment.name

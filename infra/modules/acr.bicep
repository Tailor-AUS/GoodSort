@description('Azure region for the container registry.')
param location string

@description('Globally unique Azure Container Registry name.')
@minLength(5)
@maxLength(50)
param acrName string

@description('Principal ID of the user-assigned managed identity granted AcrPull.')
param pullPrincipalId string

@description('Create the AcrPull role assignment (requires Owner or User Access Administrator).')
param deployRoleAssignments bool = false

var acrPullRoleDefinitionId = subscriptionResourceId(
  'Microsoft.Authorization/roleDefinitions',
  '7f951dda-4ed3-4680-a7ca-43fe172d538d'
)

resource acr 'Microsoft.ContainerRegistry/registries@2025-04-01' = {
  name: acrName
  location: location
  sku: {
    name: 'Basic'
  }
  properties: {
    adminUserEnabled: false
    anonymousPullEnabled: false
    publicNetworkAccess: 'Enabled'
  }
}

resource acrPullRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (deployRoleAssignments) {
  name: guid(acr.id, pullPrincipalId, acrPullRoleDefinitionId)
  scope: acr
  properties: {
    principalId: pullPrincipalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: acrPullRoleDefinitionId
  }
}

output name string = acr.name
output loginServer string = acr.properties.loginServer

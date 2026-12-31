@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

param userPrincipalId string = ''

param tags object = { }

param apps_acr_outputs_name string

param logs_outputs_name string

resource apps_mi 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: take('apps_mi-${uniqueString(resourceGroup().id)}', 128)
  location: location
  tags: tags
}

resource apps_acr 'Microsoft.ContainerRegistry/registries@2025-04-01' existing = {
  name: apps_acr_outputs_name
}

resource apps_acr_apps_mi_AcrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(apps_acr.id, apps_mi.id, subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d'))
  properties: {
    principalId: apps_mi.properties.principalId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')
    principalType: 'ServicePrincipal'
  }
  scope: apps_acr
}

resource logs 'Microsoft.OperationalInsights/workspaces@2025-02-01' existing = {
  name: logs_outputs_name
}

resource apps 'Microsoft.App/managedEnvironments@2025-07-01' = {
  name: take('apps${uniqueString(resourceGroup().id)}', 24)
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
    workloadProfiles: [
      {
        name: 'consumption'
        workloadProfileType: 'Consumption'
      }
    ]
  }
  tags: tags
}

output AZURE_LOG_ANALYTICS_WORKSPACE_NAME string = logs.name

output AZURE_LOG_ANALYTICS_WORKSPACE_ID string = logs.id

output AZURE_CONTAINER_REGISTRY_NAME string = apps_acr.name

output AZURE_CONTAINER_REGISTRY_ENDPOINT string = apps_acr.properties.loginServer

output AZURE_CONTAINER_REGISTRY_MANAGED_IDENTITY_ID string = apps_mi.id

output AZURE_CONTAINER_APPS_ENVIRONMENT_NAME string = apps.name

output AZURE_CONTAINER_APPS_ENVIRONMENT_ID string = apps.id

output AZURE_CONTAINER_APPS_ENVIRONMENT_DEFAULT_DOMAIN string = apps.properties.defaultDomain

output AZURE_CONTAINER_APPS_ENVIRONMENT_LOCATION string = toLower(replace(apps.location, ' ', ''))
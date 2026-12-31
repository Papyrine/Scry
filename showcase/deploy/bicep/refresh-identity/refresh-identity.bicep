@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

resource refresh_identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: take('refresh_identity-${uniqueString(resourceGroup().id)}', 128)
  location: location
}

output id string = refresh_identity.id

output clientId string = refresh_identity.properties.clientId

output principalId string = refresh_identity.properties.principalId

output principalName string = refresh_identity.name

output name string = refresh_identity.name
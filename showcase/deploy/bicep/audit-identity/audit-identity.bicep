@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

resource audit_identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: take('audit_identity-${uniqueString(resourceGroup().id)}', 128)
  location: location
}

output id string = audit_identity.id

output clientId string = audit_identity.properties.clientId

output principalId string = audit_identity.properties.principalId

output principalName string = audit_identity.name

output name string = audit_identity.name
@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

param apps_outputs_azure_container_apps_environment_default_domain string

param apps_outputs_azure_container_apps_environment_id string

param refresh_containerimage string

param refresh_identity_outputs_id string

param sql_outputs_sqlserverfqdn string

param refresh_identity_outputs_clientid string

param apps_outputs_azure_container_registry_endpoint string

param apps_outputs_azure_container_registry_managed_identity_id string

resource refresh 'Microsoft.App/jobs@2025-07-01' = {
  name: 'refresh'
  location: location
  properties: {
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 1800
      registries: [
        {
          server: apps_outputs_azure_container_registry_endpoint
          identity: apps_outputs_azure_container_registry_managed_identity_id
        }
      ]
    }
    environmentId: apps_outputs_azure_container_apps_environment_id
    template: {
      containers: [
        {
          image: refresh_containerimage
          name: 'refresh'
          env: [
            {
              name: 'OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY'
              value: 'in_memory'
            }
            {
              name: 'ConnectionStrings__Brindle'
              value: 'Server=tcp:${sql_outputs_sqlserverfqdn},1433;Encrypt=True;Authentication="Active Directory Default";Database=Brindle'
            }
            {
              name: 'BRINDLE_HOST'
              value: sql_outputs_sqlserverfqdn
            }
            {
              name: 'BRINDLE_PORT'
              value: '1433'
            }
            {
              name: 'BRINDLE_URI'
              value: 'mssql://${sql_outputs_sqlserverfqdn}:1433/Brindle'
            }
            {
              name: 'BRINDLE_JDBCCONNECTIONSTRING'
              value: 'jdbc:sqlserver://${sql_outputs_sqlserverfqdn}:1433;database=Brindle;encrypt=true;trustServerCertificate=false'
            }
            {
              name: 'BRINDLE_DATABASENAME'
              value: 'Brindle'
            }
            {
              name: 'Brindle__Refresh'
              value: 'true'
            }
            {
              name: 'AZURE_CLIENT_ID'
              value: refresh_identity_outputs_clientid
            }
            {
              name: 'AZURE_TOKEN_CREDENTIALS'
              value: 'ManagedIdentityCredential'
            }
          ]
        }
      ]
    }
  }
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${refresh_identity_outputs_id}': { }
      '${apps_outputs_azure_container_registry_managed_identity_id}': { }
    }
  }
}
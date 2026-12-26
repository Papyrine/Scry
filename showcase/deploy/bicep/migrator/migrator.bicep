@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

param apps_outputs_azure_container_apps_environment_default_domain string

param apps_outputs_azure_container_apps_environment_id string

param migrator_containerimage string

param migrator_identity_outputs_id string

param sql_outputs_sqlserverfqdn string

param migrator_identity_outputs_clientid string

param apps_outputs_azure_container_registry_endpoint string

param apps_outputs_azure_container_registry_managed_identity_id string

resource migrator 'Microsoft.App/jobs@2025-07-01' = {
  name: 'migrator'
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
          image: migrator_containerimage
          name: 'migrator'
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
              name: 'ConnectionStrings__messages'
              value: 'Server=tcp:${sql_outputs_sqlserverfqdn},1433;Encrypt=True;Authentication="Active Directory Default";Database=BrindleMessages'
            }
            {
              name: 'MESSAGES_HOST'
              value: sql_outputs_sqlserverfqdn
            }
            {
              name: 'MESSAGES_PORT'
              value: '1433'
            }
            {
              name: 'MESSAGES_URI'
              value: 'mssql://${sql_outputs_sqlserverfqdn}:1433/BrindleMessages'
            }
            {
              name: 'MESSAGES_JDBCCONNECTIONSTRING'
              value: 'jdbc:sqlserver://${sql_outputs_sqlserverfqdn}:1433;database=BrindleMessages;encrypt=true;trustServerCertificate=false'
            }
            {
              name: 'MESSAGES_DATABASENAME'
              value: 'BrindleMessages'
            }
            {
              name: 'ConnectionStrings__BrindleRecord'
              value: 'Server=tcp:${sql_outputs_sqlserverfqdn},1433;Encrypt=True;Authentication="Active Directory Default";Database=BrindleRecord'
            }
            {
              name: 'BRINDLERECORD_HOST'
              value: sql_outputs_sqlserverfqdn
            }
            {
              name: 'BRINDLERECORD_PORT'
              value: '1433'
            }
            {
              name: 'BRINDLERECORD_URI'
              value: 'mssql://${sql_outputs_sqlserverfqdn}:1433/BrindleRecord'
            }
            {
              name: 'BRINDLERECORD_JDBCCONNECTIONSTRING'
              value: 'jdbc:sqlserver://${sql_outputs_sqlserverfqdn}:1433;database=BrindleRecord;encrypt=true;trustServerCertificate=false'
            }
            {
              name: 'BRINDLERECORD_DATABASENAME'
              value: 'BrindleRecord'
            }
            {
              name: 'AZURE_CLIENT_ID'
              value: migrator_identity_outputs_clientid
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
      '${migrator_identity_outputs_id}': { }
      '${apps_outputs_azure_container_registry_managed_identity_id}': { }
    }
  }
}
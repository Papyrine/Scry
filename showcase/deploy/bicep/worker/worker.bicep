@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

param apps_outputs_azure_container_apps_environment_default_domain string

param apps_outputs_azure_container_apps_environment_id string

param worker_containerimage string

param worker_identity_outputs_id string

param sql_outputs_sqlserverfqdn string

param bus_outputs_servicebusendpoint string

param bus_outputs_servicebushostname string

param worker_identity_outputs_clientid string

param bus_outputs_name string

param apps_outputs_azure_container_registry_endpoint string

param apps_outputs_azure_container_registry_managed_identity_id string

resource worker 'Microsoft.App/containerApps@2025-10-02-preview' = {
  name: 'worker'
  location: location
  properties: {
    configuration: {
      activeRevisionsMode: 'Single'
      registries: [
        {
          server: apps_outputs_azure_container_registry_endpoint
          identity: apps_outputs_azure_container_registry_managed_identity_id
        }
      ]
      runtime: {
        dotnet: {
          autoConfigureDataProtection: true
        }
      }
    }
    environmentId: apps_outputs_azure_container_apps_environment_id
    template: {
      containers: [
        {
          image: worker_containerimage
          name: 'worker'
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
              name: 'ConnectionStrings__bus'
              value: bus_outputs_servicebusendpoint
            }
            {
              name: 'BUS_HOST'
              value: bus_outputs_servicebushostname
            }
            {
              name: 'BUS_URI'
              value: bus_outputs_servicebusendpoint
            }
            {
              name: 'Messaging__Transport'
              value: 'AzureServiceBus'
            }
            {
              name: 'Brindle__FreezeLasts'
              value: '00:05:00'
            }
            {
              name: 'Brindle__Lens__Delay'
              value: 'true'
            }
            {
              name: 'AZURE_CLIENT_ID'
              value: worker_identity_outputs_clientid
            }
            {
              name: 'AZURE_TOKEN_CREDENTIALS'
              value: 'ManagedIdentityCredential'
            }
          ]
        }
      ]
      scale: {
        minReplicas: 0
        maxReplicas: 1
        rules: [
          {
            name: 'waiting-work'
            custom: {
              type: 'azure-servicebus'
              metadata: {
                namespace: bus_outputs_name
                queueName: 'work'
                messageCount: '1'
              }
              identity: worker_identity_outputs_id
            }
          }
        ]
      }
    }
  }
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${worker_identity_outputs_id}': { }
      '${apps_outputs_azure_container_registry_managed_identity_id}': { }
    }
  }
}
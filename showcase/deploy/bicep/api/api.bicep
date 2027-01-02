@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

param apps_outputs_azure_container_apps_environment_default_domain string

param apps_outputs_azure_container_apps_environment_id string

param api_containerimage string

param api_identity_outputs_id string

param sql_outputs_sqlserverfqdn string

param bus_outputs_servicebusendpoint string

param bus_outputs_servicebushostname string

@secure()
param cursorkey_value string

@secure()
param recordkey_value string

param api_identity_outputs_clientid string

param apps_outputs_azure_container_registry_endpoint string

param apps_outputs_azure_container_registry_managed_identity_id string

resource api 'Microsoft.App/containerApps@2025-10-02-preview' = {
  name: 'api'
  location: location
  properties: {
    configuration: {
      secrets: [
        {
          name: 'brindle--cursorkey'
          value: cursorkey_value
        }
        {
          name: 'brindle--recordkey'
          value: recordkey_value
        }
      ]
      activeRevisionsMode: 'Single'
      ingress: {
        external: false
        targetPort: 8080
        transport: 'http'
      }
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
          image: api_containerimage
          name: 'api'
          env: [
            {
              name: 'OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY'
              value: 'in_memory'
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
              name: 'Brindle__CursorKey'
              secretRef: 'brindle--cursorkey'
            }
            {
              name: 'Brindle__RecordKey'
              secretRef: 'brindle--recordkey'
            }
            {
              name: 'Brindle__Public'
              value: 'true'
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
              name: 'Brindle__Explorer'
              value: 'true'
            }
            {
              name: 'AZURE_CLIENT_ID'
              value: api_identity_outputs_clientid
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
        maxReplicas: 2
      }
    }
  }
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${api_identity_outputs_id}': { }
      '${apps_outputs_azure_container_registry_managed_identity_id}': { }
    }
  }
}
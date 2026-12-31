@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

param apps_outputs_azure_container_apps_environment_default_domain string

param apps_outputs_azure_container_apps_environment_id string

param audit_containerimage string

param audit_identity_outputs_id string

param sql_outputs_sqlserverfqdn string

@secure()
param recordkey_value string

param audit_identity_outputs_clientid string

param apps_outputs_azure_container_registry_endpoint string

param apps_outputs_azure_container_registry_managed_identity_id string

resource audit 'Microsoft.App/containerApps@2025-10-02-preview' = {
  name: 'audit'
  location: location
  properties: {
    configuration: {
      secrets: [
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
          image: audit_containerimage
          name: 'audit'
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
              name: 'Brindle__RecordKey'
              secretRef: 'brindle--recordkey'
            }
            {
              name: 'AZURE_CLIENT_ID'
              value: audit_identity_outputs_clientid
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
      }
    }
  }
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${audit_identity_outputs_id}': { }
      '${apps_outputs_azure_container_registry_managed_identity_id}': { }
    }
  }
}
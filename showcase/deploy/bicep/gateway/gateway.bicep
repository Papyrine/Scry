@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

param apps_outputs_azure_container_apps_environment_default_domain string

param apps_outputs_azure_container_apps_environment_id string

param gateway_containerimage string

param apps_outputs_azure_container_registry_endpoint string

param apps_outputs_azure_container_registry_managed_identity_id string

resource gateway 'Microsoft.App/containerApps@2025-10-02-preview' = {
  name: 'gateway'
  location: location
  properties: {
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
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
          image: gateway_containerimage
          name: 'gateway'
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
              name: 'Gateway__Api'
              value: 'https://api.internal.${apps_outputs_azure_container_apps_environment_default_domain}'
            }
            {
              name: 'Gateway__Audit'
              value: 'https://audit.internal.${apps_outputs_azure_container_apps_environment_default_domain}'
            }
            {
              name: 'Gateway__Portal'
              value: 'portal'
            }
            {
              name: 'Gateway__HealthSeconds'
              value: '0'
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
      '${apps_outputs_azure_container_registry_managed_identity_id}': { }
    }
  }
}
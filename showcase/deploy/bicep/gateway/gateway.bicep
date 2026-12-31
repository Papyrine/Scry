@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

param apps_outputs_azure_container_apps_environment_default_domain string

param apps_outputs_azure_container_apps_environment_id string

param gateway_containerimage string

param domain string

param certificate string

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
        customDomains: (domain == 'none') ? [] : [
          {
            name: domain
            bindingType: (certificate == 'none') ? 'Disabled' : 'SniEnabled'
            certificateId: (certificate == 'none') ? null : '${apps_outputs_azure_container_apps_environment_id}/certificates/${certificate}'
          }
        ]
        ipSecurityRestrictions: (domain == 'none') ? [] : [
          {
            name: 'cloudflare-1'
            ipAddressRange: '173.245.48.0/20'
            action: 'Allow'
          }
          {
            name: 'cloudflare-2'
            ipAddressRange: '103.21.244.0/22'
            action: 'Allow'
          }
          {
            name: 'cloudflare-3'
            ipAddressRange: '103.22.200.0/22'
            action: 'Allow'
          }
          {
            name: 'cloudflare-4'
            ipAddressRange: '103.31.4.0/22'
            action: 'Allow'
          }
          {
            name: 'cloudflare-5'
            ipAddressRange: '141.101.64.0/18'
            action: 'Allow'
          }
          {
            name: 'cloudflare-6'
            ipAddressRange: '108.162.192.0/18'
            action: 'Allow'
          }
          {
            name: 'cloudflare-7'
            ipAddressRange: '190.93.240.0/20'
            action: 'Allow'
          }
          {
            name: 'cloudflare-8'
            ipAddressRange: '188.114.96.0/20'
            action: 'Allow'
          }
          {
            name: 'cloudflare-9'
            ipAddressRange: '197.234.240.0/22'
            action: 'Allow'
          }
          {
            name: 'cloudflare-10'
            ipAddressRange: '198.41.128.0/17'
            action: 'Allow'
          }
          {
            name: 'cloudflare-11'
            ipAddressRange: '162.158.0.0/15'
            action: 'Allow'
          }
          {
            name: 'cloudflare-12'
            ipAddressRange: '104.16.0.0/13'
            action: 'Allow'
          }
          {
            name: 'cloudflare-13'
            ipAddressRange: '104.24.0.0/14'
            action: 'Allow'
          }
          {
            name: 'cloudflare-14'
            ipAddressRange: '172.64.0.0/13'
            action: 'Allow'
          }
          {
            name: 'cloudflare-15'
            ipAddressRange: '131.0.72.0/22'
            action: 'Allow'
          }
        ]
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
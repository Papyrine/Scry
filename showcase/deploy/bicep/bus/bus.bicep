@description('The location for the resource(s) to be deployed.')
param location string = resourceGroup().location

param sku string = 'Standard'

resource bus 'Microsoft.ServiceBus/namespaces@2024-01-01' = {
  name: take('bus-${uniqueString(resourceGroup().id)}', 50)
  location: location
  properties: {
    disableLocalAuth: true
    publicNetworkAccess: 'Enabled'
  }
  sku: {
    name: 'Basic'
    tier: 'Basic'
  }
  tags: {
    'aspire-resource-name': 'bus'
  }
}

resource work 'Microsoft.ServiceBus/namespaces/queues@2024-01-01' = {
  name: 'work'
  parent: bus
}

resource done 'Microsoft.ServiceBus/namespaces/queues@2024-01-01' = {
  name: 'done'
  parent: bus
}

resource dead 'Microsoft.ServiceBus/namespaces/queues@2024-01-01' = {
  name: 'wolverine-dead-letter-queue'
  parent: bus
}

output serviceBusEndpoint string = bus.properties.serviceBusEndpoint

output serviceBusHostName string = split(replace(bus.properties.serviceBusEndpoint, 'https://', ''), ':')[0]

output name string = bus.name

output id string = bus.id
// What keeps a month's bill bounded: a budget on the deployment's resource group, and something
// that acts when the month's spend reaches it. Written by hand, where everything under ../bicep is
// what the AppHost publishes, because none of it is part of the app.
//
// Reaching the budget stops the four container apps. Nothing is deleted: the databases, the queues
// and the images stay, and so does the registry's fixed charge. A deployment started by hand
// starts the apps again.
//
// Azure works a budget out once a day, from costs that are themselves up to a day old, so this
// acts about a day after the spend it answers. It bounds a month, and not an hour.
//
//   az deployment group create --resource-group <group> --template-file guard.bicep \
//       --parameters amount=50 email=<address>

@description('The month\'s limit, in the currency the subscription is billed in.')
param amount int

@description('Who is told as the month\'s spend nears the limit and when it is reached.')
@secure()
param email string

@description('The first day of the month the budget began in. A budget\'s start cannot be changed once it is made, so a later deployment passes the one it finds.')
param start string = utcNow('yyyy-MM-01')

param location string = resourceGroup().location

// The hosts as the deployment names them. The migrator is a job, which runs only when started.
var apps = [
  'gateway'
  'api'
  'audit'
  'worker'
]

var management = environment().resourceManager

// Stops each app, as itself. Called by the budget below, and by anyone holding the address of its
// trigger, which is why that address is kept out of this deployment's outputs.
resource cutoff 'Microsoft.Logic/workflows@2019-05-01' = {
  name: 'brindle-cutoff'
  location: location
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    state: 'Enabled'
    definition: {
      '$schema': 'https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#'
      contentVersion: '1.0.0.0'
      triggers: {
        asked: {
          type: 'Request'
          kind: 'Http'
          inputs: {
            schema: {}
          }
        }
      }
      actions: {
        each: {
          type: 'Foreach'
          foreach: apps
          runAfter: {}
          actions: {
            stop: {
              type: 'Http'
              inputs: {
                method: 'POST'
                uri: '${management}subscriptions/${subscription().subscriptionId}/resourceGroups/${resourceGroup().name}/providers/Microsoft.App/containerApps/@{item()}/stop?api-version=2025-01-01'
                authentication: {
                  type: 'ManagedServiceIdentity'
                  audience: management
                }
              }
            }
          }
        }
      }
    }
  }
}

// All it may do: see the apps and stop them. It cannot start one, change one or read a secret.
resource stops 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: guid(resourceGroup().id, 'brindle-cutoff')
  properties: {
    roleName: 'Brindle cutoff (${resourceGroup().name})'
    description: 'Stops the container apps of the Brindle showcase when its budget is spent.'
    type: 'CustomRole'
    permissions: [
      {
        actions: [
          'Microsoft.App/containerApps/read'
          'Microsoft.App/containerApps/stop/action'
        ]
        notActions: []
      }
    ]
    assignableScopes: [
      resourceGroup().id
    ]
  }
}

resource mayStop 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, cutoff.id, stops.id)
  properties: {
    principalId: cutoff.identity.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: stops.id
  }
}

// What a budget can call. A budget cannot call a Logic App itself.
resource spent 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: 'brindle-budget'
  location: 'Global'
  properties: {
    groupShortName: 'brindle'
    enabled: true
    logicAppReceivers: [
      {
        name: 'cutoff'
        resourceId: cutoff.id
        callbackUrl: listCallbackUrl('${cutoff.id}/triggers/asked', '2019-05-01').value
        useCommonAlertSchema: false
      }
    ]
  }
}

// begin-snippet: brindleBudget
// On the group, so it counts what the deployment costs and nothing else in the subscription.
resource budget 'Microsoft.Consumption/budgets@2023-11-01' = {
  name: 'brindle-monthly'
  properties: {
    category: 'Cost'
    amount: amount
    timeGrain: 'Monthly'
    timePeriod: {
      startDate: start
    }
    notifications: {
      // Half spent: a word, and nothing done.
      half: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 50
        thresholdType: 'Actual'
        contactEmails: [
          email
        ]
      }

      // On course to spend it all: a word, while there is still time to look.
      heading: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Forecasted'
        contactEmails: [
          email
        ]
      }

      // Spent: the apps are stopped.
      spent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Actual'
        contactEmails: [
          email
        ]
        contactGroups: [
          spent.id
        ]
      }
    }
  }
}
// end-snippet

targetScope = 'subscription'

param resourceGroupName string

param location string

param principalId string

resource rg 'Microsoft.Resources/resourceGroups@2023-07-01' = {
  name: resourceGroupName
  location: location
}

module logs 'logs/logs.bicep' = {
  name: 'logs'
  scope: rg
  params: {
    location: location
  }
}

module apps_acr 'apps-acr/apps-acr.bicep' = {
  name: 'apps-acr'
  scope: rg
  params: {
    location: location
  }
}

module apps 'apps/apps.bicep' = {
  name: 'apps'
  scope: rg
  params: {
    location: location
    apps_acr_outputs_name: apps_acr.outputs.name
    logs_outputs_name: logs.outputs.name
    userPrincipalId: principalId
  }
}

module sql 'sql/sql.bicep' = {
  name: 'sql'
  scope: rg
  params: {
    location: location
  }
}

module bus 'bus/bus.bicep' = {
  name: 'bus'
  scope: rg
  params: {
    location: location
  }
}

module migrator_identity 'migrator-identity/migrator-identity.bicep' = {
  name: 'migrator-identity'
  scope: rg
  params: {
    location: location
  }
}

module migrator_roles_sql 'migrator-roles-sql/migrator-roles-sql.bicep' = {
  name: 'migrator-roles-sql'
  scope: rg
  params: {
    location: location
    sql_outputs_name: sql.outputs.name
    sql_outputs_sqlserveradminname: sql.outputs.sqlServerAdminName
    principalId: migrator_identity.outputs.principalId
    principalName: migrator_identity.outputs.principalName
  }
}

module refresh_identity 'refresh-identity/refresh-identity.bicep' = {
  name: 'refresh-identity'
  scope: rg
  params: {
    location: location
  }
}

module refresh_roles_sql 'refresh-roles-sql/refresh-roles-sql.bicep' = {
  name: 'refresh-roles-sql'
  scope: rg
  params: {
    location: location
    sql_outputs_name: sql.outputs.name
    sql_outputs_sqlserveradminname: sql.outputs.sqlServerAdminName
    principalId: refresh_identity.outputs.principalId
    principalName: refresh_identity.outputs.principalName
  }
}

module api_identity 'api-identity/api-identity.bicep' = {
  name: 'api-identity'
  scope: rg
  params: {
    location: location
  }
}

module api_roles_sql 'api-roles-sql/api-roles-sql.bicep' = {
  name: 'api-roles-sql'
  scope: rg
  params: {
    location: location
    sql_outputs_name: sql.outputs.name
    sql_outputs_sqlserveradminname: sql.outputs.sqlServerAdminName
    principalId: api_identity.outputs.principalId
    principalName: api_identity.outputs.principalName
  }
}

module api_roles_bus 'api-roles-bus/api-roles-bus.bicep' = {
  name: 'api-roles-bus'
  scope: rg
  params: {
    location: location
    bus_outputs_name: bus.outputs.name
    principalId: api_identity.outputs.principalId
  }
}

module worker_identity 'worker-identity/worker-identity.bicep' = {
  name: 'worker-identity'
  scope: rg
  params: {
    location: location
  }
}

module worker_roles_sql 'worker-roles-sql/worker-roles-sql.bicep' = {
  name: 'worker-roles-sql'
  scope: rg
  params: {
    location: location
    sql_outputs_name: sql.outputs.name
    sql_outputs_sqlserveradminname: sql.outputs.sqlServerAdminName
    principalId: worker_identity.outputs.principalId
    principalName: worker_identity.outputs.principalName
  }
}

module worker_roles_bus 'worker-roles-bus/worker-roles-bus.bicep' = {
  name: 'worker-roles-bus'
  scope: rg
  params: {
    location: location
    bus_outputs_name: bus.outputs.name
    principalId: worker_identity.outputs.principalId
  }
}

module audit_identity 'audit-identity/audit-identity.bicep' = {
  name: 'audit-identity'
  scope: rg
  params: {
    location: location
  }
}

module audit_roles_sql 'audit-roles-sql/audit-roles-sql.bicep' = {
  name: 'audit-roles-sql'
  scope: rg
  params: {
    location: location
    sql_outputs_name: sql.outputs.name
    sql_outputs_sqlserveradminname: sql.outputs.sqlServerAdminName
    principalId: audit_identity.outputs.principalId
    principalName: audit_identity.outputs.principalName
  }
}

output apps_AZURE_CONTAINER_APPS_ENVIRONMENT_DEFAULT_DOMAIN string = apps.outputs.AZURE_CONTAINER_APPS_ENVIRONMENT_DEFAULT_DOMAIN

output apps_AZURE_CONTAINER_APPS_ENVIRONMENT_ID string = apps.outputs.AZURE_CONTAINER_APPS_ENVIRONMENT_ID

output apps_AZURE_CONTAINER_REGISTRY_ENDPOINT string = apps.outputs.AZURE_CONTAINER_REGISTRY_ENDPOINT

output apps_AZURE_CONTAINER_REGISTRY_MANAGED_IDENTITY_ID string = apps.outputs.AZURE_CONTAINER_REGISTRY_MANAGED_IDENTITY_ID

output migrator_identity_id string = migrator_identity.outputs.id

output sql_sqlServerFqdn string = sql.outputs.sqlServerFqdn

output migrator_identity_clientId string = migrator_identity.outputs.clientId

output refresh_identity_id string = refresh_identity.outputs.id

output refresh_identity_clientId string = refresh_identity.outputs.clientId

output api_identity_id string = api_identity.outputs.id

output bus_serviceBusEndpoint string = bus.outputs.serviceBusEndpoint

output bus_serviceBusHostName string = bus.outputs.serviceBusHostName

output api_identity_clientId string = api_identity.outputs.clientId

output worker_identity_id string = worker_identity.outputs.id

output worker_identity_clientId string = worker_identity.outputs.clientId

output bus_name string = bus.outputs.name

output audit_identity_id string = audit_identity.outputs.id

output audit_identity_clientId string = audit_identity.outputs.clientId
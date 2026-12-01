// NYC DEP AI Assistant - Azure infrastructure (resource-group scope).
// Deploys: Log Analytics + Application Insights, Microsoft Foundry resource + project, model deployments,
// Azure AI Search (Basic, semantic ranker), Azure Container Apps (API + Blazor Web, always one warm replica),
// Azure Container Registry, user-assigned managed identities, a Foundry project connection to Search,
// least-privilege RBAC, and uptime monitoring (availability tests + email alerts).
// No keys or secrets are created or stored: every service uses Microsoft Entra ID.
//
// Two-phase deployment (handled by infra/deploy.ps1):
//   1. apiImage/webImage empty  -> foundation only (registry, identities, environment, data/AI services).
//   2. images pushed to the registry -> container apps, availability tests and alerts are created/updated.

targetScope = 'resourceGroup'

@description('Azure region for all resources.')
param location string = resourceGroup().location

@description('Short prefix used in resource names.')
@maxLength(10)
param namePrefix string = 'nycdep'

@description('Suffix to make globally-unique names.')
param nameSuffix string = substring(uniqueString(resourceGroup().id), 0, 6)

@description('Chat model and version (Global Standard deployment).')
param chatModelName string = 'gpt-4.1-mini'
param chatModelVersion string = '2025-04-14'
@description('Capacity in thousands of tokens per minute.')
param chatModelCapacity int = 100

@description('Embedding model (multilingual). Dimensions must match the search index.')
param embeddingModelName string = 'text-embedding-3-small'
param embeddingModelVersion string = '1'
param embeddingModelCapacity int = 150
param embeddingDimensions int = 1536

@description('Model deployment SKU. GlobalStandard when permitted; use DataZoneStandard for US data-zone processing.')
@allowed(['GlobalStandard', 'DataZoneStandard', 'Standard'])
param modelDeploymentSku string = 'GlobalStandard'

@description('Azure AI Search SKU.')
@allowed(['basic', 'standard'])
param searchSku string = 'basic'

@description('Search replicas. 2+ gives the 99.9% read-availability SLA (each replica is billed).')
@minValue(1)
param searchReplicaCount int = 1

@description('Full image reference for the API container (e.g. myacr.azurecr.io/nycdep-api:20261116). Empty = phase 1.')
param apiImage string = ''

@description('Full image reference for the Web container. Empty = phase 1.')
param webImage string = ''

@description('Email address that receives availability / restart alerts. Empty disables notifications.')
param alertEmail string = ''

@description('Name of the Foundry prompt agent created by the API.')
param agentName string = 'nycdep-ai-assistant'

@description('Optional: object id of a developer/user to grant data-plane roles for local development, image push and manual ingestion.')
param developerPrincipalId string = ''

@description('Optional: Entra ID tenant id for the admin API app registration.')
param adminTenantId string = tenant().tenantId

@description('Optional: client id (application id) of the admin API app registration. Empty disables admin endpoints.')
param adminApiClientId string = ''

param tags object = {
  application: 'nycdep-ai-assistant'
  environment: 'demo'
}

var baseName = '${namePrefix}-${nameSuffix}'
var foundryName = '${namePrefix}-foundry-${nameSuffix}'
var projectName = '${namePrefix}-project'
var searchName = '${namePrefix}-search-${nameSuffix}'
var registryName = '${namePrefix}acr${nameSuffix}'
var environmentName = '${namePrefix}-cae-${nameSuffix}'
var apiAppName = '${namePrefix}-ca-api-${nameSuffix}'
var webAppName = '${namePrefix}-ca-web-${nameSuffix}'
var indexName = 'nycdep-content'
var deployApps = !empty(apiImage) && !empty(webImage)
var sendAlerts = !empty(alertEmail)

// Built-in role definition ids.
var roles = {
  cognitiveServicesOpenAIUser: '5e0bd9bd-7b93-4f28-af87-19fc36ad61bd'
  azureAIUser: '53ca6127-db72-4b80-b1b0-d745d6d5456d'
  searchIndexDataContributor: '8ebe5a00-799e-43f5-93ac-243d3dce84a7'
  searchIndexDataReader: '1407120a-92aa-4202-b7e9-c0e197c71c8f'
  searchServiceContributor: '7ca78c08-252a-4471-8644-bb5ff32d4ba0'
  monitoringMetricsPublisher: '3913510d-42f4-4e42-8a64-420c390055eb'
  acrPull: '7f951dda-4ed3-4680-a7ca-43fe172d538d'
  acrPush: '8311e382-0749-4cb8-b61a-304f252e45ec'
}

// ---------------------------------------------------------------------------
// Monitoring
// ---------------------------------------------------------------------------
resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: '${baseName}-logs'
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: '${baseName}-appi'
  location: location
  tags: tags
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logAnalytics.id
    DisableLocalAuth: true // telemetry ingestion requires Entra ID (managed identity)
  }
}

// ---------------------------------------------------------------------------
// Microsoft Foundry resource, project, and model deployments
// ---------------------------------------------------------------------------
resource foundry 'Microsoft.CognitiveServices/accounts@2025-06-01' = {
  name: foundryName
  location: location
  tags: tags
  kind: 'AIServices'
  sku: { name: 'S0' }
  identity: { type: 'SystemAssigned' }
  properties: {
    customSubDomainName: foundryName
    allowProjectManagement: true
    publicNetworkAccess: 'Enabled'
    disableLocalAuth: true
  }
}

resource project 'Microsoft.CognitiveServices/accounts/projects@2025-06-01' = {
  parent: foundry
  name: projectName
  location: location
  tags: tags
  identity: { type: 'SystemAssigned' }
  properties: {
    displayName: 'NYC DEP AI Assistant'
    description: 'Prompt agent grounded exclusively in approved NYC DEP website content.'
  }
}

resource chatDeployment 'Microsoft.CognitiveServices/accounts/deployments@2025-06-01' = {
  parent: foundry
  name: chatModelName
  sku: {
    name: modelDeploymentSku
    capacity: chatModelCapacity
  }
  properties: {
    model: {
      format: 'OpenAI'
      name: chatModelName
      version: chatModelVersion
    }
    versionUpgradeOption: 'OnceNewDefaultVersionAvailable'
  }
  dependsOn: [project] // child operations on one account must not overlap
}

resource embeddingDeployment 'Microsoft.CognitiveServices/accounts/deployments@2025-06-01' = {
  parent: foundry
  name: embeddingModelName
  sku: {
    name: modelDeploymentSku
    capacity: embeddingModelCapacity
  }
  properties: {
    model: {
      format: 'OpenAI'
      name: embeddingModelName
      version: embeddingModelVersion
    }
    versionUpgradeOption: 'OnceNewDefaultVersionAvailable'
  }
  dependsOn: [chatDeployment] // deployments on one account must be created sequentially
}

// ---------------------------------------------------------------------------
// Azure AI Search (dedicated approved-content index; RBAC only)
// ---------------------------------------------------------------------------
resource search 'Microsoft.Search/searchServices@2025-05-01' = {
  name: searchName
  location: location
  tags: tags
  sku: { name: searchSku }
  identity: { type: 'SystemAssigned' }
  properties: {
    replicaCount: searchReplicaCount
    partitionCount: 1
    hostingMode: 'Default'
    publicNetworkAccess: 'enabled'
    disableLocalAuth: true
    semanticSearch: 'free'
  }
}

// Foundry project connection to the search service (used by Foundry IQ / portal playground; Entra ID auth).
resource searchConnection 'Microsoft.CognitiveServices/accounts/projects/connections@2025-06-01' = {
  parent: project
  name: 'nycdep-search'
  properties: {
    category: 'CognitiveSearch'
    target: 'https://${search.name}.search.windows.net'
    authType: 'AAD'
    isSharedToAll: true
    metadata: {
      ApiType: 'Azure'
      ResourceId: search.id
      location: location
    }
  }
}

// ---------------------------------------------------------------------------
// Identities and container registry
// ---------------------------------------------------------------------------
// User-assigned identities exist before the apps, so image-pull and data-plane roles are in place at first start.
resource apiIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${baseName}-id-api'
  location: location
  tags: tags
}

resource webIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${baseName}-id-web'
  location: location
  tags: tags
}

resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: registryName
  location: location
  tags: tags
  sku: { name: 'Basic' }
  properties: {
    adminUserEnabled: false
    publicNetworkAccess: 'Enabled'
  }
}

// ---------------------------------------------------------------------------
// Azure Container Apps (Consumption) - API and Web, each pinned to one always-warm replica
// ---------------------------------------------------------------------------
resource containerEnv 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: environmentName
  location: location
  tags: tags
  properties: {
    appLogsConfiguration: { destination: 'azure-monitor' } // keyless; routed by the diagnostic setting below
    workloadProfiles: [
      { name: 'Consumption', workloadProfileType: 'Consumption' }
    ]
    zoneRedundant: false
  }
}

resource containerEnvLogs 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  scope: containerEnv
  name: 'to-log-analytics'
  properties: {
    workspaceId: logAnalytics.id
    logs: [{ categoryGroup: 'allLogs', enabled: true }]
  }
}

var foundryOpenAIEndpoint = 'https://${foundryName}.openai.azure.com/openai/v1/'
var foundryProjectEndpoint = 'https://${foundryName}.services.ai.azure.com/api/projects/${projectName}'

// Probes use the dependency-free liveness endpoint so a transient Search/Foundry issue never restarts the app.
var apiProbes = [
  { type: 'Startup', httpGet: { path: '/api/health/live', port: 8080 }, initialDelaySeconds: 3, periodSeconds: 5, failureThreshold: 24 }
  { type: 'Liveness', httpGet: { path: '/api/health/live', port: 8080 }, periodSeconds: 30, failureThreshold: 3 }
  { type: 'Readiness', httpGet: { path: '/api/health/live', port: 8080 }, periodSeconds: 10, failureThreshold: 3 }
]
var webProbes = [
  { type: 'Startup', httpGet: { path: '/healthz', port: 8080 }, initialDelaySeconds: 3, periodSeconds: 5, failureThreshold: 24 }
  { type: 'Liveness', httpGet: { path: '/healthz', port: 8080 }, periodSeconds: 30, failureThreshold: 3 }
  { type: 'Readiness', httpGet: { path: '/healthz', port: 8080 }, periodSeconds: 10, failureThreshold: 3 }
]

resource apiApp 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: apiAppName
  location: location
  tags: union(tags, { 'azd-service-name': 'api' })
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${apiIdentity.id}': {} }
  }
  properties: {
    managedEnvironmentId: containerEnv.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
      }
      registries: [{ server: registry.properties.loginServer, identity: apiIdentity.id }]
    }
    template: {
      containers: [
        {
          name: 'api'
          image: apiImage
          resources: { cpu: json('0.5'), memory: '1Gi' }
          probes: apiProbes
          env: [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
            { name: 'AZURE_CLIENT_ID', value: apiIdentity.properties.clientId }
            { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', value: appInsights.properties.ConnectionString }
            { name: 'Foundry__ManagedIdentityClientId', value: apiIdentity.properties.clientId }
            { name: 'Foundry__ProjectEndpoint', value: foundryProjectEndpoint }
            { name: 'Foundry__OpenAIEndpoint', value: foundryOpenAIEndpoint }
            { name: 'Foundry__ChatDeployment', value: chatDeployment.name }
            { name: 'Foundry__EmbeddingDeployment', value: embeddingDeployment.name }
            { name: 'Foundry__EmbeddingModelName', value: embeddingModelName }
            { name: 'Foundry__EmbeddingDimensions', value: string(embeddingDimensions) }
            { name: 'Foundry__AgentName', value: agentName }
            { name: 'Foundry__AnswerMode', value: 'Agent' }
            { name: 'Foundry__ProvisionAgentOnStartup', value: 'true' }
            { name: 'Search__Endpoint', value: 'https://${search.name}.search.windows.net' }
            { name: 'Search__IndexName', value: indexName }
            { name: 'Ingestion__ScheduleEnabled', value: 'true' }
            { name: 'Ingestion__ScheduleInterval', value: '7.00:00:00' }
            { name: 'Ingestion__RunOnStartupWhenIndexEmpty', value: 'true' }
            { name: 'AzureAd__TenantId', value: empty(adminApiClientId) ? '' : adminTenantId }
            { name: 'AzureAd__ClientId', value: adminApiClientId }
          ]
        }
      ]
      // Exactly one replica: never scales to zero (no cold starts); single instance keeps in-memory state consistent.
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
  dependsOn: [apiAcrPull]
}

resource webApp 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: webAppName
  location: location
  tags: union(tags, { 'azd-service-name': 'web' })
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${webIdentity.id}': {} }
  }
  properties: {
    managedEnvironmentId: containerEnv.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto' // HTTP/1.1, HTTP/2 and WebSockets (Blazor Server)
        allowInsecure: false
        stickySessions: { affinity: 'sticky' }
      }
      registries: [{ server: registry.properties.loginServer, identity: webIdentity.id }]
    }
    template: {
      containers: [
        {
          name: 'web'
          image: webImage
          resources: { cpu: json('0.5'), memory: '1Gi' }
          probes: webProbes
          env: [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
            { name: 'AZURE_CLIENT_ID', value: webIdentity.properties.clientId }
            { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', value: appInsights.properties.ConnectionString }
            { name: 'Api__BaseUrl', value: 'https://${apiApp!.properties.configuration.ingress.fqdn}' }
          ]
        }
      ]
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
  dependsOn: [webAcrPull]
}

// ---------------------------------------------------------------------------
// RBAC (least privilege)
// ---------------------------------------------------------------------------
resource apiAcrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: registry
  name: guid(registry.id, apiIdentity.id, roles.acrPull)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.acrPull)
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource webAcrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: registry
  name: guid(registry.id, webIdentity.id, roles.acrPull)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.acrPull)
    principalId: webIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// API: call models + agents, create/write the search index, publish telemetry.
resource apiOpenAIUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: foundry
  name: guid(foundry.id, apiIdentity.id, roles.cognitiveServicesOpenAIUser)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.cognitiveServicesOpenAIUser)
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource apiAIUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: foundry
  name: guid(foundry.id, apiIdentity.id, roles.azureAIUser)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.azureAIUser)
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource apiSearchData 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: search
  name: guid(search.id, apiIdentity.id, roles.searchIndexDataContributor)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.searchIndexDataContributor)
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource apiSearchService 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: search
  name: guid(search.id, apiIdentity.id, roles.searchServiceContributor)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.searchServiceContributor)
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource apiTelemetry 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: appInsights
  name: guid(appInsights.id, apiIdentity.id, roles.monitoringMetricsPublisher)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.monitoringMetricsPublisher)
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// Web: telemetry only (it never talks to Foundry or Search directly).
resource webTelemetry 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: appInsights
  name: guid(appInsights.id, webIdentity.id, roles.monitoringMetricsPublisher)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.monitoringMetricsPublisher)
    principalId: webIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// Search service identity: integrated vectorizer calls the embedding deployment.
resource searchOpenAIUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: foundry
  name: guid(foundry.id, search.id, roles.cognitiveServicesOpenAIUser)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.cognitiveServicesOpenAIUser)
    principalId: search.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// Foundry project identity: read-only access to the approved index (Foundry IQ / playground).
resource projectSearchReader 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: search
  name: guid(search.id, project.id, roles.searchIndexDataReader)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.searchIndexDataReader)
    principalId: project.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// Optional developer access for local runs, image push and manual ingestion.
var developerRoles = empty(developerPrincipalId) ? [] : [
  { scope: 'foundry', role: roles.azureAIUser }
  { scope: 'foundry', role: roles.cognitiveServicesOpenAIUser }
  { scope: 'search', role: roles.searchIndexDataContributor }
  { scope: 'search', role: roles.searchServiceContributor }
  { scope: 'registry', role: roles.acrPush }
]

resource devFoundryRoles 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for r in filter(developerRoles, x => x.scope == 'foundry'): {
  scope: foundry
  name: guid(foundry.id, developerPrincipalId, r.role)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', r.role)
    principalId: developerPrincipalId
    principalType: 'User'
  }
}]

resource devSearchRoles 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for r in filter(developerRoles, x => x.scope == 'search'): {
  scope: search
  name: guid(search.id, developerPrincipalId, r.role)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', r.role)
    principalId: developerPrincipalId
    principalType: 'User'
  }
}]

resource devRegistryRoles 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for r in filter(developerRoles, x => x.scope == 'registry'): {
  scope: registry
  name: guid(registry.id, developerPrincipalId, r.role)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', r.role)
    principalId: developerPrincipalId
    principalType: 'User'
  }
}]

// ---------------------------------------------------------------------------
// Uptime monitoring: availability tests from 3 US locations + email alerts
// ---------------------------------------------------------------------------
resource alertActionGroup 'Microsoft.Insights/actionGroups@2023-01-01' = if (sendAlerts) {
  name: '${baseName}-ag-uptime'
  location: 'Global'
  tags: tags
  properties: {
    groupShortName: 'nycdepup'
    enabled: true
    emailReceivers: [
      { name: 'owner', emailAddress: alertEmail, useCommonAlertSchema: true }
    ]
  }
}

var alertActions = sendAlerts ? [{ actionGroupId: alertActionGroup.id }] : []
var testLocations = [
  { Id: 'us-il-ch1-azr' } // Central US (Chicago)
  { Id: 'us-tx-sn1-azr' } // South Central US
  { Id: 'us-va-ash-azr' } // East US
]

// Deep check: API process + Azure AI Search index + Foundry agent (GET /api/health returns 503 if any is down).
var apiTestName = '${baseName}-avail-api'
var webTestName = '${baseName}-avail-web'

resource apiWebTest 'Microsoft.Insights/webtests@2022-06-15' = if (deployApps) {
  name: apiTestName
  location: location
  tags: union(tags, { 'hidden-link:${appInsights.id}': 'Resource' })
  kind: 'standard'
  properties: {
    SyntheticMonitorId: apiTestName
    Name: 'NYC DEP API + Search + Foundry health'
    Kind: 'standard'
    Enabled: true
    Frequency: 600
    Timeout: 60
    RetryEnabled: true
    Locations: testLocations
    Request: {
      RequestUrl: 'https://${apiApp!.properties.configuration.ingress.fqdn}/api/health'
      HttpVerb: 'GET'
      ParseDependentRequests: false
    }
    ValidationRules: { ExpectedHttpStatusCode: 200, SSLCheck: true, SSLCertRemainingLifetimeCheck: 7 }
  }
}

resource webWebTest 'Microsoft.Insights/webtests@2022-06-15' = if (deployApps) {
  name: webTestName
  location: location
  tags: union(tags, { 'hidden-link:${appInsights.id}': 'Resource' })
  kind: 'standard'
  properties: {
    SyntheticMonitorId: webTestName
    Name: 'NYC DEP website'
    Kind: 'standard'
    Enabled: true
    Frequency: 900
    Timeout: 60
    RetryEnabled: true
    Locations: testLocations
    Request: {
      RequestUrl: 'https://${webApp!.properties.configuration.ingress.fqdn}/'
      HttpVerb: 'GET'
      ParseDependentRequests: false
    }
    ValidationRules: { ExpectedHttpStatusCode: 200, SSLCheck: true, SSLCertRemainingLifetimeCheck: 7 }
  }
}

var availabilityTests = deployApps ? [
  { key: 'api', title: 'NYC DEP API + Search + Foundry health', testId: apiWebTest.id }
  { key: 'web', title: 'NYC DEP website', testId: webWebTest.id }
] : []

resource availabilityAlerts 'Microsoft.Insights/metricAlerts@2018-03-01' = [for t in availabilityTests: {
  name: '${baseName}-alert-down-${t.key}'
  location: 'global'
  tags: tags
  properties: {
    description: '${t.title} failed from 2 or more locations.'
    severity: 1
    enabled: true
    scopes: [t.testId, appInsights.id]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.WebtestLocationAvailabilityCriteria'
      webTestId: t.testId
      componentId: appInsights.id
      failedLocationCount: 2
    }
    actions: alertActions
  }
}]

var containerAppIds = deployApps ? [
  { key: 'api', id: apiApp.id }
  { key: 'web', id: webApp.id }
] : []

resource restartAlerts 'Microsoft.Insights/metricAlerts@2018-03-01' = [for app in containerAppIds: {
  name: '${baseName}-alert-restarts-${app.key}'
  location: 'global'
  tags: tags
  properties: {
    description: 'Container app ${app.key} restarted repeatedly (possible crash loop).'
    severity: 2
    enabled: true
    scopes: [app.id]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          name: 'restarts'
          criterionType: 'StaticThresholdCriterion'
          metricNamespace: 'Microsoft.App/containerApps'
          metricName: 'RestartCount'
          operator: 'GreaterThan'
          threshold: 2
          timeAggregation: 'Total'
        }
      ]
    }
    actions: alertActions
  }
}]

// ---------------------------------------------------------------------------
// Outputs
// ---------------------------------------------------------------------------
output foundryAccountName string = foundry.name
output foundryProjectName string = project.name
output foundryProjectEndpoint string = foundryProjectEndpoint
output foundryOpenAIEndpoint string = foundryOpenAIEndpoint
output chatDeploymentName string = chatDeployment.name
output embeddingDeploymentName string = embeddingDeployment.name
output searchServiceName string = search.name
output searchEndpoint string = 'https://${search.name}.search.windows.net'
output searchIndexName string = indexName
output registryName string = registry.name
output registryLoginServer string = registry.properties.loginServer
output containerEnvironmentName string = containerEnv.name
output apiAppName string = apiAppName
output webAppName string = webAppName
output apiUrl string = deployApps ? 'https://${apiApp!.properties.configuration.ingress.fqdn}' : ''
output webUrl string = deployApps ? 'https://${webApp!.properties.configuration.ingress.fqdn}' : ''
output appInsightsName string = appInsights.name

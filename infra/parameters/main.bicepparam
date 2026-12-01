using '../main.bicep'

// Demo deployment: Central US, GPT-4.1-mini + text-embedding-3-small (Global Standard), AI Search Basic, Azure Container Apps.
param location = 'centralus'
param namePrefix = 'nycdep'
param chatModelName = 'gpt-4.1-mini'
param chatModelVersion = '2025-04-14'
param chatModelCapacity = 100
param embeddingModelName = 'text-embedding-3-small'
param embeddingModelVersion = '1'
param embeddingModelCapacity = 150
param embeddingDimensions = 1536
param modelDeploymentSku = 'GlobalStandard'
param searchSku = 'basic'
param searchReplicaCount = 1
param agentName = 'nycdep-ai-assistant'

// Set to your Entra object id (az ad signed-in-user show --query id -o tsv) for local development access.
param developerPrincipalId = 'a3c96aca-d725-4c56-bbe9-a67cd233c780'

// Set after creating the admin API app registration (see docs/azure-setup.md). Empty = admin endpoints disabled.
param adminApiClientId = 'ba56f690-f531-45cf-81ad-73a9fa15eefa'

// Uptime alerts (availability tests + restart alerts) are emailed here. Empty disables notifications.
param alertEmail = 'saurangpatel@microsoft.com'

// Container images are supplied by infra/deploy.ps1 (phase 2). Leave empty here.
param apiImage = ''
param webImage = ''

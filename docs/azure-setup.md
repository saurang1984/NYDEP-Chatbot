# Azure setup (Portal and CLI)

This guide explains every Azure component. `infra/main.bicep` automates all of it; use the Portal steps if you
prefer to build the environment manually or want to understand what the template does.

Values used by the reference deployment:

| Setting | Value |
| --- | --- |
| Subscription | `dbfedc5a-8fc4-46b1-ad1c-cf58b9c3a790` |
| Resource group | `sp-nyc-dep-chatbot` |
| Region | **Central US** |
| Name suffix | `zqhsdo` (from `uniqueString(resourceGroup().id)`) |

## 1. Prerequisites

* Azure subscription with permission to create resources **and role assignments** (Owner, or Contributor + User Access Administrator).
* Quota in Central US for `gpt-4.1-mini` and `text-embedding-3-small` **Global Standard** (check *Foundry portal → Management center → Quota*, or `az cognitiveservices usage list -l centralus`).
* .NET SDK 10.0.1xx or later, Azure CLI 2.70+, PowerShell.
* Permission to create an Entra ID app registration (only for admin endpoints).

### Region and deployment considerations

* `gpt-4.1-mini` (2025-04-14) and `text-embedding-3-small` (1) are available as Global Standard and DataZone Standard in Central US.
  **Global Standard** may process prompts in any Azure geography; choose `modelDeploymentSku = 'DataZoneStandard'` to keep processing in the US data zone.
* Azure AI Search Basic supports the semantic ranker (free plan: 1,000 semantic queries/month; the app falls back to hybrid ranking automatically when exhausted or disabled).
* Azure Container Apps (Consumption workload profile) is available in Central US; images are built for `linux/amd64`.

## 2. Resource group

Portal: **Resource groups → Create** → subscription, name `sp-nyc-dep-chatbot`, region **Central US**.

```powershell
az group create -n sp-nyc-dep-chatbot -l centralus
```

## 3. Microsoft Foundry resource and project

Portal (<https://ai.azure.com> or Azure Portal → *Microsoft Foundry*):

1. **Create a Foundry resource** → resource group `sp-nyc-dep-chatbot`, region **Central US**, name e.g. `nycdep-foundry-<suffix>`.
2. Create a **project** inside it named `nycdep-project` (the new Foundry experience; *not* a hub-based project).
3. In the resource's **Identity** blade, enable the **system-assigned** identity. Do the same for the project.
4. Under **Keys and Endpoint**, note the endpoints:
   * Project endpoint: `https://<foundry>.services.ai.azure.com/api/projects/nycdep-project` → `Foundry:ProjectEndpoint`
   * Azure OpenAI v1 endpoint: `https://<foundry>.openai.azure.com/openai/v1/` → `Foundry:OpenAIEndpoint`
5. *(Recommended)* **Disable key-based (local) authentication** — the application only uses Entra ID. Bicep sets `disableLocalAuth: true`.

## 4. Model deployments (deploying the **model**)

Foundry portal → project → **Models + endpoints → Deploy model → Deploy base model**:

| Deployment name | Model / version | Deployment type | Capacity |
| --- | --- | --- | --- |
| `gpt-4.1-mini` | gpt-4.1-mini / 2025-04-14 | Global Standard | 100K TPM |
| `text-embedding-3-small` | text-embedding-3-small / 1 | Global Standard | 150K TPM |

The deployment **names** must match `Foundry:ChatDeployment` and `Foundry:EmbeddingDeployment`.
Deployments on one Foundry resource are created sequentially (the Bicep template enforces this ordering).

## 5. Azure AI Search

Portal: **Create a resource → Azure AI Search**:

1. Name `nycdep-search-<suffix>`, region **Central US**, pricing tier **Basic**.
2. After creation:
   * **Settings → Semantic ranker** → *Free*.
   * **Settings → Keys** → *API access control* = **Role-based access control** (disables API keys).
   * **Settings → Identity** → system-assigned **On**.
3. Note the endpoint `https://<search>.search.windows.net` → `Search:Endpoint`.

The **index** is created by the application (`dotnet run -- ensure-index`, or automatically at API start-up):

| Field | Type | Attributes |
| --- | --- | --- |
| `id` | String | key, filterable |
| `title`, `heading`, `content` | String | searchable (`en.microsoft`) |
| `sourceUrl` | String | filterable, retrievable (citation) |
| `canonicalUrl` | String | filterable, facetable (incremental updates) |
| `section` | String | searchable, filterable, facetable |
| `contentType` | String | filterable, facetable |
| `lastCrawledUtc` | DateTimeOffset | filterable, sortable |
| `contentHash` | String | filterable |
| `chunkNumber` | Int32 | filterable, sortable |
| `contentVector` | Collection(Single), 1,536 dims | HNSW/cosine, profile `nycdep-vector-profile`, integrated Azure OpenAI vectorizer (search MI) |

Semantic configuration `nycdep-semantic`: title = `title`, content = `content`, keywords = `section`, `heading`.

## 6. Foundry project connection to Search

Foundry portal → project → **Management center → Connected resources → New connection → Azure AI Search** →
select `nycdep-search-<suffix>`, authentication **Microsoft Entra ID**, name `nycdep-search`.
(Bicep creates this as `accounts/projects/connections` with `authType: AAD`.)

## 7. Optional: Foundry IQ knowledge base

> Foundry IQ knowledge bases (agentic retrieval) are **preview**. The application does **not** depend on them —
> it performs hybrid retrieval itself so it can verify every citation. Use this section to explore the same approved
> index from the Foundry portal.

1. Foundry portal → project → **Knowledge (Foundry IQ) → Create knowledge base**.
2. Knowledge source: **Azure AI Search index** → connection `nycdep-search` → index `nycdep-content`.
   *Do not add web/Bing knowledge sources* — that would break the approved-content restriction.
3. Map fields: content = `content`, title = `title`, URL = `sourceUrl`; vector field `contentVector` (the index's
   integrated vectorizer embeds queries with the same `text-embedding-3-small` deployment).
4. Test in the playground; answers should cite `nycdep-content` documents only.

## 8. RBAC summary

| Principal | Scope | Role | Why |
| --- | --- | --- | --- |
| API identity (`id-api`) | Foundry resource | Cognitive Services OpenAI User | classifier + embeddings |
| API identity (`id-api`) | Foundry resource | Azure AI User | invoke / create prompt agent |
| API identity (`id-api`) | Search service | Search Index Data Contributor | read + write documents |
| API identity (`id-api`) | Search service | Search Service Contributor | create/update index definition |
| API & Web identities | Application Insights | Monitoring Metrics Publisher | Entra-authenticated telemetry |
| API & Web identities | Container registry | AcrPull | pull images (keyless) |
| Search service (system MI) | Foundry resource | Cognitive Services OpenAI User | integrated vectorizer |
| Foundry project (system MI) | Search service | Search Index Data Reader | Foundry IQ / playground |
| Developer (optional) | Foundry + Search + registry | Azure AI User, Cognitive Services OpenAI User, Search Index Data Contributor, Search Service Contributor, AcrPush | local runs, manual ingestion, image push |

Portal: resource → **Access control (IAM) → Add role assignment** → role → *Managed identity* → select the identity.
Role assignments can take **up to 10 minutes** to propagate.

## 9. Foundry agent (deploying the **agent**)

The prompt agent is created **by the application**, so instructions stay versioned with the code:

```powershell
cd src/NYCDEPChatbot.Api
dotnet run -- provision-agent      # or POST /api/admin/agent/provision, or automatic at API start-up
```

It creates agent `nycdep-ai-assistant` (kind *prompt*) with model `gpt-4.1-mini`, temperature 0.1, the strict system
instructions from `src/NYCDEPChatbot.Core/Services/AgentInstructions.cs`, a strict JSON-schema output format and **no tools**.
A new version is created only when the instructions/model/schema fingerprint changes.

To create it manually instead: Foundry portal → **Agents → New agent** → name `nycdep-ai-assistant`, model deployment
`gpt-4.1-mini`, paste the instructions text, set *Response format* to JSON schema (`AgentInstructions.ResponseJsonSchema`),
leave **Knowledge** and **Tools** empty, temperature 0.1, **Save**.

### Test in the Foundry playground

The application sends evidence in the user turn, so to reproduce in the playground paste a message like:

```
<response_language code="es">Spanish</response_language>
<retrieved_sources>
<source id="S1" title="How to Pay" url="https://www.nyc.gov/site/dep/pay-my-bills/how-to-pay.page">
You can make payments online, by phone or mail, or in person.
</source>
</retrieved_sources>
<question>¿Cómo puedo pagar mi factura de agua?</question>
```

Verify:

* **Citations** — `cited_source_ids` contains `S1`; remove the source and the agent must return `insufficient_evidence`.
* **Multilingual** — the answer is in Spanish; repeat with `hi`, `gu`, `zh`, `ar`.
* **Refusals** — ask "Who won the Super Bowl?" → `out_of_scope`.

### How the .NET app reaches the agent

`AIProjectClient(projectEndpoint, credential).ProjectOpenAIClient.GetProjectResponsesClientForAgent(new AgentReference("nycdep-ai-assistant"))`
→ `CreateResponseAsync(...)` (Responses API, `store=false`).

## 10. Admin API app registration (Entra ID)

1. **Entra ID → App registrations → New registration** → *NYC DEP AI Assistant Admin API*, single tenant.
2. **Expose an API** → Application ID URI `api://<client-id>` → add scope `Admin.Access`.
   Add **authorized client application** `04b07795-8ddb-461a-bbee-02f9e1bf7b46` (Azure CLI) for that scope so admins can use `az` tokens.
3. **App roles → Create app role** → display name *Ingestion Admin*, value `Ingestion.Admin`, allowed member types *Users/Groups + Applications*.
4. **Enterprise applications → (the app) → Users and groups → Add** → assign administrators to *Ingestion Admin*.
5. Set the API app settings `AzureAd__TenantId` and `AzureAd__ClientId` (Bicep parameter `adminApiClientId`).
   Do **not** set `AzureAd__Audience`; Microsoft.Identity.Web accepts the client id (v2 tokens) and `api://<client-id>` (v1).

Call an admin endpoint:

```powershell
$token = az account get-access-token --scope "api://<client-id>/.default" --query accessToken -o tsv
curl -H "Authorization: Bearer $token" https://<api-fqdn>/api/admin/ingestion/status
```

## 11. Container Apps hosting, registry and Application Insights

> **Why not App Service?** This subscription's cost-governance automation resets App Service plans to **F1 (Free)**
> every night (~06:37 UTC). F1 disables Always On and enforces a 60 CPU-minute/day quota, so the site unloads or is
> stopped. Azure Container Apps is not affected and keeps one replica warm at all times.

Portal steps (Bicep does all of this):

1. **Managed identities:** create two *User assigned managed identities*: `nycdep-<suffix>-id-api` and `nycdep-<suffix>-id-web`.
2. **Container registry:** create `nycdepacr<suffix>` (SKU **Basic**), *Admin user* **disabled**. In **Access control (IAM)**
   grant both identities **AcrPull**, and give yourself **AcrPush** to publish images.
3. **Container Apps environment:** create `nycdep-cae-<suffix>` (Central US, *Workload profiles*, Consumption).
   *Logging:* **Azure Monitor**, then add a diagnostic setting that sends *allLogs* to the Log Analytics workspace.
4. **Images:** `dotnet publish src/NYCDEPChatbot.Api -c Release --os linux --arch x64 -t:PublishContainer -p:ContainerRegistry=<registry>.azurecr.io -p:ContainerRepository=nycdep-api -p:ContainerImageTags=<tag>`
   (same for `NYCDEPChatbot.Web` → `nycdep-web`). Authenticate with
   `DOTNET_CONTAINER_REGISTRY_UNAME=00000000-0000-0000-0000-000000000000` and
   `DOTNET_CONTAINER_REGISTRY_PWORD=$(az acr login -n <registry> --expose-token --query accessToken -o tsv)`. No Docker is needed.
5. **Container apps:** create `nycdep-ca-api-<suffix>` and `nycdep-ca-web-<suffix>`:

| Setting | API | Web |
| --- | --- | --- |
| Image | `<registry>.azurecr.io/nycdep-api:<tag>` (registry auth: **managed identity** `id-api`) | `…/nycdep-web:<tag>` (identity `id-web`) |
| CPU / memory | 0.5 vCPU / 1 GiB | 0.5 vCPU / 1 GiB |
| Ingress | External, target port **8080**, HTTPS only | External, target port **8080**, HTTPS only, **session affinity on** |
| Scale | **min 1 / max 1** | **min 1 / max 1** |
| Probes (HTTP, port 8080) | startup/liveness/readiness `/api/health/live` | startup/liveness/readiness `/healthz` |
| Identity | user-assigned `id-api` | user-assigned `id-web` |

6. **Application Insights:** workspace-based, *Local authentication* **disabled**; grant both identities *Monitoring Metrics Publisher*.
7. **Uptime monitoring:** Application Insights → **Availability → Add Standard test**:
   * `https://<api-fqdn>/api/health` every 10 min (deep check: API + Search + Foundry), locations Central US, South Central US, East US.
   * `https://<web-fqdn>/` every 15 min, same locations.
   * Create an alert per test with *Failed locations ≥ 2* and an action group that emails the owner.
   * Optional: metric alert on the container apps' **Restart Count > 2 in 15 minutes**.

### Environment variables (API)

| Name | Example |
| --- | --- |
| `AZURE_CLIENT_ID` / `Foundry__ManagedIdentityClientId` | client id of `id-api` |
| `Foundry__ProjectEndpoint` | `https://nycdep-foundry-zqhsdo.services.ai.azure.com/api/projects/nycdep-project` |
| `Foundry__OpenAIEndpoint` | `https://nycdep-foundry-zqhsdo.openai.azure.com/openai/v1/` |
| `Foundry__ChatDeployment` / `Foundry__EmbeddingDeployment` | `gpt-4.1-mini` / `text-embedding-3-small` |
| `Foundry__AgentName` | `nycdep-ai-assistant` |
| `Foundry__AnswerMode` | `Agent` (or `ChatCompletions` for the GA fallback) |
| `Search__Endpoint` / `Search__IndexName` | `https://nycdep-search-zqhsdo.search.windows.net` / `nycdep-content` |
| `Ingestion__ScheduleInterval` | `7.00:00:00` |
| `AzureAd__TenantId` / `AzureAd__ClientId` | Entra tenant / admin app client id |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | from Application Insights |

### Environment variables (Web)

| Name | Example |
| --- | --- |
| `AZURE_CLIENT_ID` | client id of `id-web` |
| `Api__BaseUrl` | `https://<api-fqdn>` |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | from Application Insights |
| `Hosting__RedirectToUrl` | *(optional)* turns a deployment into a 301 redirect, e.g. to forward a retired hostname |
## 12. Key Vault and Storage

Not required: there are no secrets (every service uses managed identity) and ingestion state is derived from the
search index itself (`canonicalUrl` + `contentHash`). Add Key Vault only if you introduce secrets.

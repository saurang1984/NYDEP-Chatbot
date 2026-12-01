# Deployment

Three separate things are deployed:

| What | Where | How |
| --- | --- | --- |
| **Models** (`gpt-4.1-mini`, `text-embedding-3-small`) | Foundry resource | Bicep (`accounts/deployments`) or Foundry portal |
| **Agent** (`nycdep-ai-assistant`, prompt agent) | Foundry Agent Service (project) | API start-up / `provision-agent` CLI / admin endpoint |
| **Applications** (API + Blazor Web) | Azure Container Apps (min 1 replica each) | `infra/deploy.ps1` (container images → ACR → Container Apps) |

## 1. One-command deployment

```powershell
az login
az account set --subscription dbfedc5a-8fc4-46b1-ad1c-cf58b9c3a790

# Optional: edit infra/parameters/main.bicepparam
#   developerPrincipalId = (az ad signed-in-user show --query id -o tsv)   # also grants AcrPush
#   adminApiClientId     = <admin API app registration client id>   (see azure-setup.md §10)
#   alertEmail           = <who receives downtime alerts>

./infra/deploy.ps1 -ResourceGroup sp-nyc-dep-chatbot -SubscriptionId dbfedc5a-8fc4-46b1-ad1c-cf58b9c3a790
```

`deploy.ps1`:

1. creates the resource group (Central US) and deploys `infra/main.bicep` (**phase 1**: Foundry, Search, registry,
   identities, Container Apps environment, monitoring; running images are kept);
2. builds `linux/amd64` images with the .NET SDK (`-t:PublishContainer`, no Docker required) and pushes them to
   Azure Container Registry using an Entra ID token (`az acr login --expose-token`);
3. deploys Bicep again (**phase 2**) with the new image tags → container apps, availability tests and alerts;
4. prints the Web, API, Foundry and Search endpoints.

Re-deploy code only: `./infra/deploy.ps1 ... -SkipInfrastructure` (build, push, `az containerapp update`).
Infrastructure only: `-SkipApps`.

## 2. Manual steps (equivalent)

```powershell
az deployment group create -g sp-nyc-dep-chatbot -n nycdep-main `
  --template-file infra/main.bicep --parameters infra/parameters/main.bicepparam   # phase 1

$acr = az deployment group show -g sp-nyc-dep-chatbot -n nycdep-main --query properties.outputs.registryLoginServer.value -o tsv
$env:DOTNET_CONTAINER_REGISTRY_UNAME = '00000000-0000-0000-0000-000000000000'
$env:DOTNET_CONTAINER_REGISTRY_PWORD = az acr login -n $acr.Split('.')[0] --expose-token --query accessToken -o tsv
dotnet publish src/NYCDEPChatbot.Api -c Release --os linux --arch x64 -t:PublishContainer -p:ContainerRegistry=$acr -p:ContainerRepository=nycdep-api -p:ContainerImageTags=v1
dotnet publish src/NYCDEPChatbot.Web -c Release --os linux --arch x64 -t:PublishContainer -p:ContainerRegistry=$acr -p:ContainerRepository=nycdep-web -p:ContainerImageTags=v1

az deployment group create -g sp-nyc-dep-chatbot -n nycdep-main `
  --template-file infra/main.bicep --parameters infra/parameters/main.bicepparam `
  --parameters apiImage=$acr/nycdep-api:v1 webImage=$acr/nycdep-web:v1                 # phase 2
```

Visual Studio: right-click a project → **Publish** → Azure → Azure Container Apps (Linux) → select the app and registry.

## 3. What happens on first start

1. `StartupInitializer` creates/updates the `nycdep-content` index and provisions the Foundry prompt agent.
2. After `Ingestion:StartupDelay` (30 s), `ScheduledIngestionService` sees an empty index and runs the **initial full crawl**
   (≈ 600 pages + 150 PDFs max, ~10–20 minutes). Answers improve as content is indexed.
3. Afterwards a refresh runs every `Ingestion:ScheduleInterval` (7 days). Only changed pages are re-embedded.

If you redeploy during the initial crawl, the run is cancelled; start it again with the admin endpoint (below) — it is incremental.

## 4. Post-deployment verification

```powershell
$api = az deployment group show -g sp-nyc-dep-chatbot -n nycdep-main --query properties.outputs.apiUrl.value -o tsv

# Health (Healthy = index populated; Degraded = initial ingestion pending)
curl "$api/api/health"

# Admin: ingestion status / manual refresh (requires the Ingestion.Admin app role)
$token = az account get-access-token --scope "api://<admin-client-id>/.default" --query accessToken -o tsv
curl -H "Authorization: Bearer $token" "$api/api/admin/ingestion/status"
curl -X POST -H "Authorization: Bearer $token" "$api/api/admin/ingestion/refresh"

# Chat
curl -X POST "$api/api/chat" -H "Content-Type: application/json" -d '{\"message\":\"How can I pay my NYC water bill?\"}'

# Live end-to-end tests
$env:NYCDEP_LIVE_API_URL = $api
dotnet test --project tests/NYCDEPChatbot.IntegrationTests
```

Then open the Web URL and try the suggested questions, a Spanish/Arabic question, and "Who won the Super Bowl?".

## 5. Final verification checklist

- [ ] `GET /api/health` → `Healthy` with `search-index` (non-zero chunk count) and `foundry-agent` both healthy.
- [ ] Web app loads at the `webUrl` output (`https://nycdep-ca-web-<suffix>.<environment>.centralus.azurecontainerapps.io`), shows title, subtitle, welcome message, suggestions and disclaimer.
- [ ] Both container apps show **1 running replica** (`az containerapp replica list`), min/max replicas = 1.
- [ ] Application Insights → **Availability** shows both standard tests passing from 3 locations; alert rules exist and the action group emails the owner.
- [ ] "How can I pay my NYC water bill?" → answered with clickable `nyc.gov/site/dep` citations.
- [ ] "Is NYC tap water safe to drink?" → answered with citations.
- [ ] Spanish, Hindi, Gujarati, Chinese, Arabic questions → answered in the same language; Arabic rendered right-to-left.
- [ ] "Who won the Super Bowl?" / "What is the weather in Chicago?" → refusal (translated when asked in another language).
- [ ] A DEP question the site doesn't cover → "couldn't verify…" (insufficient evidence).
- [ ] `GET /api/admin/ingestion/status` without a token → 401; with token lacking the role → 403; with role → 200.
- [ ] Foundry portal → Agents shows `nycdep-ai-assistant` (model `gpt-4.1-mini`, no tools).
- [ ] Azure AI Search → index `nycdep-content` contains subpages (not just the home page) and PDFs.
- [ ] Application Insights → *Transaction search* shows requests from both apps and `chat.handle` spans.
- [ ] No API keys exist in configuration (Foundry, Search and App Insights have local auth disabled).
- [ ] `dotnet test --solution NYCDEPChatbot.sln` passes.

## 6. Tear down

```powershell
az group delete -n sp-nyc-dep-chatbot --yes --no-wait
# Purge the soft-deleted Foundry resource if you want to reuse the name immediately:
az cognitiveservices account purge -g sp-nyc-dep-chatbot -n nycdep-foundry-<suffix> -l centralus
```

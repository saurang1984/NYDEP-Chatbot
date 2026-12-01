# Troubleshooting

| Symptom | Likely cause | Fix |
| --- | --- | --- |
| `/api/health` → `Degraded: Index is empty` | Initial ingestion still running or was interrupted by a redeploy | Wait 10–20 min, or `POST /api/admin/ingestion/refresh`; check `GET /api/admin/ingestion/status` |
| `/api/health` → 503 `Search index unreachable` | Missing *Search Index Data Contributor* role, RBAC not propagated, wrong `Search__Endpoint` | Verify role assignments on the search service; wait up to 10 min after assignment |
| Every answer is `error` | Foundry call failing (403 = missing *Cognitive Services OpenAI User* / *Azure AI User*; 404 = deployment/agent name mismatch) | Check App Insights exceptions for the correlation id; verify `Foundry__*` settings and roles |
| `404 agent not found` | Agent not provisioned (start-up provisioning failed) | `POST /api/admin/agent/provision` or `dotnet run -- provision-agent`; or set `Foundry__AnswerMode=ChatCompletions` |
| Every DEP question is `insufficient-evidence` | Index empty/partial, semantic ranker threshold too strict, or semantic quota exhausted | Check chunk count; lower `Chat__MinRerankerScore` (e.g. 1.0); app falls back to hybrid ranking when semantic is unavailable |
| Answers in the wrong language | UI language selector set to a fixed language | Set it to *Automatic* |
| Admin endpoint 401 `The audience '(null)' is invalid` | `AzureAd__Audience` set to `api://…` while the token is v2 (aud = client id) | Remove `AzureAd__Audience`; keep `AzureAd__ClientId` and `AzureAd__TenantId` |
| Admin endpoint 401 without token / 403 with token | Expected / user lacks `Ingestion.Admin` role | Assign the app role in *Enterprise applications → Users and groups* |
| `az account get-access-token --scope api://…/.default` fails with consent error | Azure CLI not pre-authorized | Add client `04b07795-8ddb-461a-bbee-02f9e1bf7b46` under *Expose an API → Authorized client applications* |
| Local run hangs then `ManagedIdentityCredential … IMDS` | Old credential chain probing IMDS on a dev box | The app uses Azure CLI/azd/VS credentials locally; run `az login` and ensure developer roles are assigned |
| Zip deploy fails: `rsync … runtimes\win\lib…: Invalid argument` | (Legacy App Service hosting) zip created by Windows PowerShell 5 `Compress-Archive` | Not applicable to Container Apps; use PowerShell 7 / 7-Zip if you deploy to App Service |
| Website was reachable, later "not loading" on App Service; plan shows **F1** | Subscription cost-governance automation resets App Service plans to F1 nightly (~06:37 UTC), disabling Always On and enforcing a 60 CPU-min/day quota | Hosting moved to Azure Container Apps (min 1 replica). Do not rely on App Service in this subscription unless an exemption is granted |
| Container app shows 0 replicas / "Activation failed" | Image pull failed (missing AcrPull) or the container crashed at start | `az containerapp logs show -g <rg> -n <app> --type system`; check *AcrPull* on the identity and the startup probe (`/api/health/live`, `/healthz` on port 8080) |
| `dotnet publish -t:PublishContainer` → 401 pushing to ACR | Token expired or missing AcrPush | Re-run `deploy.ps1` (fetches a fresh token); grant yourself *AcrPush* (`developerPrincipalId`) |
| Downtime alert email received | An availability test failed from ≥ 2 locations | Open `GET /api/health` — the failing check (`search-index` or `foundry-agent`) is named; then check the app's system/console logs |
| Bicep: `Another operation is in progress on the resource …foundry…` | Project and model deployments created concurrently | Fixed in `main.bicep` via `dependsOn`; re-run the deployment |
| Bicep: `InsufficientQuota` for model deployment | Not enough Global Standard TPM in Central US | Lower `chatModelCapacity`/`embeddingModelCapacity`, request quota, or use `DataZoneStandard` |
| `dotnet test`: "Testing with VSTest target is no longer supported" | .NET 10 SDK + Microsoft.Testing.Platform | Keep `global.json` `test.runner = Microsoft.Testing.Platform`; use `dotnet test --solution …` |
| Blazor UI shows reconnect banner repeatedly | WebSockets blocked by a proxy, or the web container restarted | Container Apps ingress supports WebSockets with `transport: auto` and sticky sessions; check the web app's restart count |
| Crawl aborted: `Unable to read robots.txt` / consecutive failures | nyc.gov unreachable or throttling | Retry later; increase `Crawler__RequestDelayMilliseconds`; existing indexed content is retained |
| Crawl `BlockedByRobots` high | Site robots.txt changed | Expected — the crawler honours robots.txt |
| Pages missing from index | Depth/page caps reached, URL outside allowlist, or extraction found no text | Increase `Crawler__MaxDepth`/`MaxPages`; check `KnowledgeSource__AllowedPagePathPrefixes`; see run `recentErrors` |
| 429 from `/api/chat` | Rate limit hit | Adjust `RateLimiting__PerClientPerMinute` / `GlobalPerMinute` |

## Diagnostics

* Every chat response contains `correlationId` (also the `X-Correlation-Id` header) = the OpenTelemetry trace id.
  In Application Insights: **Transaction search** → search the id, or run
  `traces | where message has "<correlationId>"`.
* Chat log line: `Chat {CorrelationId} … completed: status=… reason=… language=… scope=… injection=… citations=…`.
  `reason` values: `classifier`, `prompt-injection`, `no-results`, `below-reranker-threshold`, `agent`, `no-valid-citations`, `search-failure`, `generation-failure`, `ok`.
* Ingestion summary log: `Ingestion {RunId} finished: state=… pages=… docs=… added=… updated=… unchanged=… deleted=… failed=…`.
* Container logs: `az containerapp logs show -g sp-nyc-dep-chatbot -n nycdep-ca-api-<suffix> --follow` (add `--type system` for platform events), or Log Analytics table `ContainerAppConsoleLogs_CL` / `ContainerAppSystemLogs_CL`.
* User message text is **not** logged unless `Chat__LogUserMessages=true` (avoid in production).

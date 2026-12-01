# NYC DEP AI Assistant

A multilingual, retrieval-augmented chatbot that answers questions **only** from the official
[NYC Department of Environmental Protection website](https://www.nyc.gov/site/dep/index.page), built with
**.NET 10**, **Blazor**, **ASP.NET Core**, **Microsoft Foundry (Agent Service, prompt agent)** and **Azure AI Search**.

> ⚠️ **Informational demonstration only.** This project is not operated by or affiliated with NYC DEP and is not
> official customer support. It cannot access accounts, take payments, or submit service requests.

| | |
| --- | --- |
| Chat model | `gpt-4.1-mini` (Global Standard) |
| Embeddings | `text-embedding-3-small`, 1,536 dims (multilingual) |
| Agent | Foundry **prompt agent** `nycdep-ai-assistant` (no tools; JSON-schema output) |
| Retrieval | Azure AI Search Basic — hybrid BM25 + vector, semantic re-ranking |
| Hosting | **Azure Container Apps** (API + Blazor Web, one always-warm replica each), Central US |
| Ingestion | .NET crawler hosted as a `BackgroundService` in the API (scheduled + manual) |
| Auth | Managed identity everywhere (keyless); Entra ID app role for admin endpoints |
| Monitoring | Application Insights (OpenTelemetry, Entra-authenticated ingestion), availability tests from 3 US locations, email alerts |

## Architecture

![NYC DEP AI Assistant — Azure architecture](docs/images/architecture.svg)

Numbered steps show the question-answering path; dashed lines are ingestion, deployment, telemetry and admin
control. A high-resolution [PNG](docs/images/architecture.png) is available for slides, and
[docs/architecture.md](docs/architecture.md) covers the data flow, guardrail layers, availability design and cost.

## Highlights

* **Strict knowledge boundaries** — eight independent layers: input validation, deterministic injection guard,
  model topic classification *before* retrieval, allowlisted index, evidence-sufficiency gate, strict agent
  instructions with untrusted-data delimiters, structured output, and server-side citation/URL validation.
  See [docs/architecture.md](docs/architecture.md#5-layered-knowledge-boundary-enforcement).
* **Multilingual** — automatic language detection; answers in the user's language (English, Spanish, Hindi,
  Gujarati, Chinese, Arabic, French, Bengali, Urdu, Russian, Korean and more); right-to-left layout for Arabic/Urdu;
  URLs and official names preserved.
* **Verified citations** — every answer lists the NYC DEP pages/PDFs it used; invented or external sources are rejected.
* **Incremental ingestion** — robots.txt-aware crawler, content hashing, stale/obsolete chunk removal with safety stops.

## Repository layout

```
NYCDEPChatbot.sln
src/
  NYCDEPChatbot.Core/            contracts, options, guardrails, orchestration (no Azure deps)
  NYCDEPChatbot.Ingestion/       crawler, HTML/PDF extraction, pipeline, scheduler
  NYCDEPChatbot.Infrastructure/  Azure AI Search, Foundry agent, embeddings, classifier
  NYCDEPChatbot.Api/             ASP.NET Core API (+ CLI: ingest | ensure-index | provision-agent)
  NYCDEPChatbot.Web/             Blazor Web App (Interactive Server)
tests/
  NYCDEPChatbot.UnitTests/       guardrail, ingestion, orchestration tests (xUnit v3)
  NYCDEPChatbot.IntegrationTests/ API tests (WebApplicationFactory) + opt-in live E2E tests
infra/
  main.bicep, parameters/, deploy.ps1
docs/
  architecture.md, azure-setup.md, deployment.md, testing.md, troubleshooting.md
```

## Quick start (local)

Prerequisites: .NET SDK 10.0.1xx+, Azure CLI, an Azure deployment of `infra/main.bicep` (or equivalent resources),
and the data-plane roles listed in [docs/azure-setup.md](docs/azure-setup.md#8-rbac-summary) for your user.

```powershell
az login
cd src/NYCDEPChatbot.Api
dotnet user-secrets set "Foundry:ProjectEndpoint" "https://<foundry>.services.ai.azure.com/api/projects/<project>"
dotnet user-secrets set "Foundry:OpenAIEndpoint"  "https://<foundry>.openai.azure.com/openai/v1/"
dotnet user-secrets set "Search:Endpoint"         "https://<search>.search.windows.net"

dotnet run -- ensure-index       # create/update the search index
dotnet run -- provision-agent    # create/update the Foundry prompt agent
dotnet run -- ingest             # crawl nyc.gov/site/dep and index it (≈10–20 minutes)
dotnet run --launch-profile https   # API on https://localhost:7106

# second terminal
cd src/NYCDEPChatbot.Web
dotnet run --launch-profile https   # UI on https://localhost:7083 (Api:BaseUrl = https://localhost:7106)
```

> User secrets are only used for convenience here; none of these values are secret.

## Tests

```powershell
dotnet test --solution NYCDEPChatbot.sln            # unit + integration (offline, fakes for Azure)
$env:NYCDEP_LIVE_API_URL = "https://<api-app>.<environment>.centralus.azurecontainerapps.io"
dotnet test --project tests/NYCDEPChatbot.IntegrationTests   # + live end-to-end tests
```

See [docs/testing.md](docs/testing.md) for the test matrix, expected outcomes and acceptance criteria.

## Deploy to Azure

```powershell
az login
./infra/deploy.ps1 -ResourceGroup <rg> -SubscriptionId <subscription-id>
```

The script deploys `infra/main.bicep`, builds Linux container images with the .NET SDK (no Docker required), pushes
them to Azure Container Registry with an Entra ID token, rolls out both Container Apps, and prints the URLs. On first
start the API creates the index, provisions the Foundry agent, and runs the initial crawl automatically. Full
instructions (including Azure Portal steps) are in [docs/deployment.md](docs/deployment.md) and
[docs/azure-setup.md](docs/azure-setup.md).

### Availability

Both apps run on Azure Container Apps with `minReplicas = 1`, so they never scale to zero or cold-start. Startup,
liveness and readiness probes restart a hung container automatically. Availability tests from three US regions
exercise the website and the deep health check (API, Azure AI Search and the Foundry agent) and send an email alert
when two or more locations fail. App Service is no longer used because the subscription's cost-governance automation
downgrades App Service plans to F1 (Free) every night.

## API

| Method | Path | Auth | Purpose |
| --- | --- | --- | --- |
| POST | `/api/chat` | anonymous, rate-limited | `{ message, conversationId?, preferredLanguage? }` → `{ conversationId, answer, status, language, languageName, isRightToLeft, citations[], correlationId }` |
| POST | `/api/chat/new` | anonymous | start a conversation |
| GET | `/api/health` | anonymous | deep health: Search index chunk count + Foundry agent reachability (503 if either is down) |
| GET | `/api/health/live` | anonymous | liveness only (used by container probes) |
| GET | `/api/admin/ingestion/status` | Entra ID, role `Ingestion.Admin` | current/last run, counts, next scheduled run |
| POST | `/api/admin/ingestion/refresh` | Entra ID, role `Ingestion.Admin` | start a refresh (409 if running) |
| POST | `/api/admin/agent/provision` | Entra ID, role `Ingestion.Admin` | create/update the Foundry agent version |

`status` is one of `answered`, `out-of-scope`, `insufficient-evidence`, `greeting`, `error`.

## Documentation

* [Architecture & data flow](docs/architecture.md) (diagrams, security model, cost)
* [Azure setup — Portal and CLI](docs/azure-setup.md) (Foundry, models, agent, Search, RBAC, Foundry IQ)
* [Deployment](docs/deployment.md) (Bicep, publish, verification checklist)
* [Testing](docs/testing.md)
* [Troubleshooting](docs/troubleshooting.md)



## The 30-second version

> "It's a chatbot that only knows what's on the NYC DEP website. Every week it reads the site and files away what it finds. When someone asks a question, in any language, it looks up the relevant pages, writes an answer using only those pages, and shows the links it used. If the website doesn't cover it, the bot says so instead of guessing."

## An analogy that works for most audiences

Think of it as **a research librarian with one bookshelf**:

| Librarian | In the system |
| --- | --- |
| The only bookshelf she's allowed to use: the NYC DEP website | `nyc.gov/site/dep` |
| Each week she re-reads the shelf and updates her card catalog | Ingestion worker → Azure AI Search index |
| A visitor asks a question at the desk, in any language | The website (chat window) |
| She checks it's a DEP question, then pulls the most relevant cards | Topic check, then search |
| She writes the answer from those cards only and attaches references | Foundry AI agent, with citations |
| A supervisor checks every reference before it goes out | Citation checks run by the app, not the AI |
| She politely declines anything off-topic | Refusals ("I can only answer NYC DEP questions…") |

## The diagram in five boxes

Point to the diagram left to right and say one sentence each:

1. **Users:** "People use a normal website, with no login and no personal data."
2. **The application (Container Apps):** "Two small always-on services: the chat screen and the 'brain' that runs the rules."
3. **The knowledge base (AI Search):** "A searchable copy of the DEP website, about 380 pages and PDFs, refreshed weekly."
4. **The AI (Microsoft Foundry):** "Microsoft's AI models. They're only ever shown DEP text and are told to answer from it alone."
5. **Monitoring:** "We test the site from three US locations every 10–15 minutes and get an email if it's down."

## What happens when someone asks a question (steps ① to ⑦)

"Let's follow one question: *'¿Cómo puedo pagar mi factura de agua?'* (How can I pay my water bill?)"

1. The user types it on the website.
2. The website passes it to the application.
3. The AI checks: *Is this about DEP? What language is it?* → Yes, Spanish.
4. The question is converted into a form that can be searched by meaning, not just keywords.
5. Search finds the best-matching DEP pages, such as "How to Pay".
6. The AI writes the answer in Spanish using only those pages.
7. The app checks every link is a real DEP page it actually used, then shows the answer with clickable sources.

"If step 3 says it's off-topic, like *'Who won the Super Bowl?'*, the bot stops there and politely declines. It never even searches."

## Why customers can trust it

Lead with these, because they're usually the real concerns:

- **It can't make things up.** It answers only from DEP pages, and an answer without a verified DEP citation is never shown.
- **It stays on topic.** Off-topic questions are refused, including attempts to trick it ("ignore your instructions…").
- **It speaks the user's language.** Spanish, Chinese, Arabic, Hindi, Gujarati and more, with right-to-left layout for Arabic and Urdu.
- **It's secure by design.** There are no passwords or keys stored anywhere; services trust each other through Microsoft identity. It doesn't collect personal data.
- **It's always on and watched.** It never goes to sleep, it restarts itself if it hangs, and we're emailed within about 15 minutes if anything is down.
- **It stays current.** It re-reads the website weekly, and only the pages that changed are processed again.

## Likely customer questions

| Question | Short answer |
| --- | --- |
| "Will it use ChatGPT's general knowledge?" | No. It only sees DEP passages, and the app rejects answers it can't trace back to one. |
| "What if the website changes?" | The weekly refresh picks it up, and an admin can trigger an update on demand. |
| "Can it pay bills or open complaints?" | No. It's informational only and links users to the official pages. |
| "Where does our data go?" | Everything runs in our Azure account in Central US. Questions aren't stored, and the AI service doesn't keep conversations. |
| "What does it cost?" | Roughly $115–120 a month for a demo, mostly the search service. The AI costs about a fifth of a cent per question. |
| "Can it be added to the real DEP website?" | Yes. The chat API can sit behind any website or app. |



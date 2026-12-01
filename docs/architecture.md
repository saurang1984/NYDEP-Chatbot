# Architecture — NYC DEP AI Assistant

> Informational demonstration. Not operated by NYC DEP and not official customer support.

## 1. Goals and constraints

| Requirement | How it is met |
| --- | --- |
| Answer **only** from the NYC DEP website | Dedicated Azure AI Search index populated exclusively by an allowlisted crawler; the agent has **no tools and no internet**; evidence is supplied by the backend; citations are validated server-side. |
| Refuse unrelated questions | Two independent pre-retrieval layers (deterministic guard + model classifier) and an agent-level `out_of_scope` status. |
| Refuse when evidence is missing | Evidence-sufficiency gate (semantic reranker threshold) before generation; agent must return `insufficient_evidence`; answers without a valid citation are withheld. |
| Multilingual, same-language replies | Classifier detects language; agent answers in that language; system messages are pre-translated for 11 languages; RTL for Arabic/Urdu. |
| C#/.NET, managed identity, no keys | .NET 10, `DefaultAzureCredential` everywhere; Foundry, Search and App Insights all have local (key) auth **disabled**. |

## 2. Component diagram

![NYC DEP AI Assistant — Azure architecture](images/architecture.svg)

High-resolution PNG: [images/architecture.png](images/architecture.png). The same topology as Mermaid (renders on
GitHub and in VS Code's Markdown preview):

```mermaid
flowchart LR
    subgraph Browser
        U[User]
    end

    subgraph ACA["Azure Container Apps (Consumption, .NET 10, min 1 replica each)"]
        W["NYCDEPChatbot.Web<br/>Blazor Web App (Interactive Server)"]
        A["NYCDEPChatbot.Api<br/>ASP.NET Core minimal API"]
        S["Scheduled ingestion<br/>(BackgroundService)"]
    end

    subgraph Foundry["Microsoft Foundry resource + project"]
        M1["gpt-4.1-mini<br/>(Global Standard)"]
        M2["text-embedding-3-small<br/>(Global Standard)"]
        AG["Prompt agent<br/>nycdep-ai-assistant<br/>(no tools)"]
    end

    subgraph Search["Azure AI Search (Basic)"]
        IDX[("nycdep-content index<br/>keyword + vector + semantic")]
    end

    subgraph Ops["Monitoring"]
        AI["Application Insights<br/>+ Log Analytics"]
        AV["Availability tests<br/>(3 US regions)"]
        AL["Alert rules → email"]
    end

    ACR["Azure Container Registry<br/>(images, AcrPull via MI)"]
    DEP["nyc.gov/site/dep<br/>(+ allowlisted /assets/dep PDFs)"]
    ENTRA["Microsoft Entra ID<br/>(admin app role)"]

    U -- "1 HTTPS / WebSocket" --> W
    W -- "2 REST (server-side)" --> A
    A -- "3 classify + detect language" --> M1
    A -- "4 embed query" --> M2
    A -- "5 hybrid + semantic search" --> IDX
    A -- "6 grounded generation (Responses API)" --> AG
    AG --> M1
    S -. crawl (robots.txt, rate-limited) .-> DEP
    S -. embed chunks .-> M2
    S -. upsert / delete .-> IDX
    ACR -. image pull .-> W
    ACR -. image pull .-> A
    A -. telemetry (MI) .-> AI
    W -. telemetry (MI) .-> AI
    AV -. probe /api/health + website .-> A
    AV --> AL
    ENTRA -. JWT for /api/admin/* .-> A
```

## 3. Solution structure

| Project | Responsibility |
| --- | --- |
| `NYCDEPChatbot.Core` | Contracts/DTOs, options, interfaces, and all guardrail logic: `UrlPolicy`, `HeuristicScopeGuard`, `EvidenceEvaluator`, `CitationValidator`, `ParagraphTextChunker`, `GroundingPrompt`, `AgentInstructions`, `ChatOrchestrator`, language utilities and built-in translations. No Azure SDK dependencies → fully unit-testable. |
| `NYCDEPChatbot.Ingestion` | `WebsiteCrawler` (BFS, robots.txt, delays, retries, size/page caps), `HtmlContentExtractor` (AngleSharp), `PdfContentExtractor` (PdfPig), `IngestionPipeline` (incremental), `IngestionCoordinator` (single-run gate + status), `ScheduledIngestionService`. |
| `NYCDEPChatbot.Infrastructure` | Azure implementations: `AzureSearchIndexManager/Writer/Retriever`, `OpenAIEmbeddingGenerator`, `OpenAIQueryAnalyzer`, `FoundryAgentAnswerGenerator`, `ChatCompletionsAnswerGenerator` (stable fallback), `FoundryAgentProvisioner`. |
| `NYCDEPChatbot.Api` | Endpoints, validation, Entra ID admin auth, rate limiting, health checks, safe error handling, OpenTelemetry → App Insights, CLI commands (`ingest`, `ensure-index`, `provision-agent`). |
| `NYCDEPChatbot.Web` | Blazor chat UI. Calls the API from the server (no keys/endpoints in the browser). |
| `tests/*` | xUnit v3 unit tests (guardrails, ingestion, orchestration) and integration tests (`WebApplicationFactory`) + opt-in live E2E tests. |
| `infra/` | `main.bicep`, parameters, `deploy.ps1`. |

## 4. End-to-end data flow

### 4.1 Ingestion (offline / scheduled)

1. **Start** – `ScheduledIngestionService` runs an initial full crawl when the index is empty and then every `Ingestion:ScheduleInterval` (default 7 days). Admins can trigger `POST /api/admin/ingestion/refresh`; `dotnet run --project src/NYCDEPChatbot.Api -- ingest` runs it from a shell. `IngestionCoordinator` guarantees only one run at a time.
2. **Crawl** – BFS from `https://www.nyc.gov/site/dep/index.page`. `UrlPolicy` canonicalises URLs (`www1.nyc.gov`/`nyc.gov` → `www.nyc.gov`, https, lowercase path, no query/fragment) and classifies them:
   * **Page** – `/site/dep/**`, `/html/dep/**` (`.page/.html/.shtml`).
   * **Document** – PDFs under `/site/dep/**` or the **document allowlist** `/assets/dep/**`, only when linked from an approved page.
   * **Redirect** – short links such as `https://nyc.gov/dep/lead`; fetched, then the **final** URL is re-validated.
   * Everything else (other agencies, account portals, third-party sites) is never fetched.
   `robots.txt` is honoured (incl. `Crawl-delay`), requests are sequential with a 750 ms delay, retries use exponential backoff + jitter and respect `Retry-After`; page/document/size/depth caps and an abort after 25 consecutive failures prevent excessive crawling.
3. **Extract** – HTML: template chrome (header, nav, sidebar menu, share/print widgets, footer, scripts) is removed; headings, paragraphs, lists and tables are kept; soft-404 pages are skipped. PDF: text per page (max 80 pages).
4. **Hash & compare** – SHA-256 of normalised text. Same hash as indexed → skipped (no re-embedding). Duplicate content at another URL → skipped.
5. **Chunk** – heading-scoped paragraphs packed to ~1,400 characters with overlap; each chunk is prefixed `Title › Heading` and keeps `sourceUrl`, `canonicalUrl`, `section`, `contentType`, `lastCrawledUtc`, `contentHash`, `chunkNumber`.
6. **Embed** – `text-embedding-3-small` (1,536 dims; multilingual).
7. **Index** – merge-or-upload with deterministic ids (`sha256(url)[..32]-NNNN`); stale chunk ids of updated pages are deleted. After a **complete** crawl, sources no longer present are deleted — unless they failed transiently, or fewer than 60 % of indexed sources were seen (safety stop).

### 4.2 Question answering (online)

```mermaid
sequenceDiagram
    autonumber
    participant UI as Blazor Web
    participant API as Chat API
    participant G as Deterministic guard
    participant C as Classifier (gpt-4.1-mini)
    participant S as AI Search
    participant AG as Foundry prompt agent
    UI->>API: POST /api/chat {message, conversationId, preferredLanguage}
    API->>API: validate (length, charset, ids), rate limit
    API->>G: injection patterns, DEP keyword signals
    API->>C: language, scope, standalone English query (+ translated refusals)
    alt out_of_scope / injection without DEP question
        API-->>UI: status=out-of-scope (localized refusal)
    else greeting
        API-->>UI: status=greeting (localized)
    else in scope
        API->>S: hybrid (BM25 + vector) + semantic rerank, top 8
        API->>API: evidence gate (approved URL, reranker ≥ 1.2)
        alt no sufficient evidence
            API-->>UI: status=insufficient-evidence
        else evidence
            API->>AG: Responses API (agent reference, store=false) with S1..Sn passages
            AG-->>API: {"status","answer","cited_source_ids"}
            API->>API: citation ids ⊆ supplied ids, URLs approved, strip unretrieved URLs
            API-->>UI: status=answered + citations (or insufficient-evidence)
        end
    end
```

Conversation history (last 6 turns, in memory, 30-minute idle expiry) is used only to resolve follow-ups; the agent instructions forbid treating it as a factual source.

## 5. Layered knowledge-boundary enforcement

| # | Layer | Where | Fails closed? |
| --- | --- | --- | --- |
| 1 | Input validation + rate limiting | `ChatRequestValidator`, ASP.NET rate limiter | yes (400/429) |
| 2 | Deterministic injection / keyword guard | `HeuristicScopeGuard` | yes – refuses injection-only prompts even if the model is fooled |
| 3 | Model topic classification before retrieval | `OpenAIQueryAnalyzer` (strict JSON schema) | falls back to the deterministic classifier |
| 4 | Allowlisted index only | crawler + `UrlPolicy`; single index name; RBAC | yes |
| 5 | Evidence sufficiency | `EvidenceEvaluator` | yes – no generation without evidence |
| 6 | Strict agent instructions, no tools, untrusted-data delimiters | `AgentInstructions`, `GroundingPrompt` | — |
| 7 | Structured output contract | JSON schema on the agent; unparseable → insufficient | yes |
| 8 | Citation + URL validation | `CitationValidator` | yes – no valid citation → no answer |

## 6. Foundry agent design

* **Kind:** prompt agent (`DeclarativeAgentDefinition`) named `nycdep-ai-assistant`, model `gpt-4.1-mini`, temperature 0.1, JSON-schema text format, **no tools**.
* **Provisioning:** `FoundryAgentProvisioner` (API start-up or `provision-agent` CLI/admin endpoint) creates a new agent version only when the model/instructions/schema fingerprint changes.
* **Invocation:** `AIProjectClient.ProjectOpenAIClient.GetProjectResponsesClientForAgent(new AgentReference(name))` → `CreateResponseAsync` with `store=false`.
* **Why the backend retrieves instead of attaching a search tool:** deterministic, testable control of *which* passages the model sees and server-side verification that every citation maps to a supplied passage. The same index is also connected to the Foundry project (`nycdep-search` connection) so it can be used as a **Foundry IQ knowledge source** in the portal (see [azure-setup.md](azure-setup.md#7-optional-foundry-iq-knowledge-base)).
* **Stable fallback:** `Foundry:AnswerMode=ChatCompletions` uses GA Chat Completions with the identical instructions and schema.

### Preview / GA status

| Feature | Status (Nov 2026) | Stable alternative |
| --- | --- | --- |
| `Azure.AI.Projects` 2.0.1 agent administration | GA package | — |
| OpenAI .NET Responses API types (`OPENAI001`) | marked experimental in the OpenAI SDK | `AnswerMode=ChatCompletions` |
| Foundry IQ knowledge bases (agentic retrieval) | preview | backend hybrid retrieval (default) |
| Semantic ranker on Basic tier | GA (free plan: 1,000 queries/month) | hybrid RRF ranking (automatic fallback) |

## 7. Security model

* **Identity:** API and Web use **user-assigned** managed identities (created before the apps, so image-pull and data roles exist at first start). Roles: API → *AcrPull* (registry), *Cognitive Services OpenAI User* + *Azure AI User* (Foundry), *Search Index Data Contributor* + *Search Service Contributor* (Search), *Monitoring Metrics Publisher* (App Insights). Web → *AcrPull* and *Monitoring Metrics Publisher* only. Search MI → *Cognitive Services OpenAI User* (integrated vectorizer). Project MI → *Search Index Data Reader*.
* **No secrets:** local auth disabled on Foundry, Search and App Insights; the container registry admin user is disabled (pulls use managed identity, pushes use an Entra token); no Key Vault is required because there is nothing secret to store.
* **Admin endpoints:** Microsoft Entra ID bearer tokens for app registration *NYC DEP AI Assistant Admin API* with app role `Ingestion.Admin`. Without configuration, a deny-all scheme is used.
* **Transport:** HTTPS only at the Container Apps ingress (HTTP is redirected), TLS 1.2+, HSTS; `nosniff`, `X-Frame-Options: DENY`, no-referrer policies.
* **Privacy:** user messages are not logged by default (`Chat:LogUserMessages=false`); conversations live only in memory; agent responses are not stored (`store=false`); the UI warns users not to enter account or payment data.
* **Abuse:** per-client (20/min) and global (300/min) chat limits; request body ≤ 16 KB; message ≤ 1,000 characters.

## 8. Availability design

| Concern | Mitigation |
| --- | --- |
| Idle unload / cold start | Container Apps `minReplicas = 1` on both apps (never scales to zero). |
| Hung or crashed process | Startup, liveness and readiness probes on `/api/health/live` and `/healthz` → automatic container restart. Probes deliberately ignore Search/Foundry so a dependency blip never restarts the app. |
| Platform changes by subscription governance | App Service was dropped: the subscription's cost-governance automation resets App Service plans to F1 (Free) nightly, which disables Always On and imposes a 60 CPU-minute/day quota. Container Apps are not affected. |
| Deployments | Single-revision mode with probes: the new revision must be ready before traffic moves (no downtime). |
| Search / Foundry outage | `GET /api/health` returns 503 with the failing check named; availability test alerts within ~15 minutes. Chat degrades to a localized error, never a stack trace. |
| Detection | Availability tests from Central, South Central and East US (API deep check every 10 min, website every 15 min) → alert when ≥ 2 locations fail; restart-loop alerts per app. Alerts are emailed to `alertEmail`. |
| Data durability | The index lives in Azure AI Search (managed, persistent) and is rebuilt from nyc.gov by the crawler if ever lost. |
| Higher SLA (optional) | `searchReplicaCount = 2` gives the Azure AI Search 99.9% read SLA (+~$74/month). Container Apps can be made zone-redundant with a VNet-integrated environment. |

## 9. Cost considerations (small demo, Central US, approximate list prices)

| Resource | SKU | Approx. monthly |
| --- | --- | --- |
| Azure AI Search | Basic (1 replica/partition) | ~$74 |
| Container Apps – API + Web | Consumption, 0.5 vCPU / 1 GiB each, 1 replica, mostly idle | ~$20–25 (idle rate $0.000003 per vCPU-s and GiB-s; active vCPU $0.000024/s; monthly free grant applies) |
| Container Registry | Basic | ~$5 |
| Availability tests | 2 standard tests × 3 locations (10/15-min interval) | ~$11 |
| Metric alerts | 4 rules | < $1 |
| Foundry – gpt-4.1-mini | Global Standard, pay per token | ≈ $0.0017 per question (~$2 per 1,000 questions) |
| Foundry – text-embedding-3-small | Global Standard | < $0.15 / month (incremental weekly crawl) |
| Application Insights / Log Analytics | Pay-as-you-go | ~$0–5 (first 5 GB free) |
| **Total** | | **≈ $112–120 / month** at light demo traffic |

Search Basic is the dominant cost. Delete the resource group when the demo is no longer needed.

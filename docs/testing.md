# Testing

```powershell
dotnet test --solution NYCDEPChatbot.sln          # all offline tests (no Azure needed)
dotnet test --project tests/NYCDEPChatbot.UnitTests
$env:NYCDEP_LIVE_API_URL = "https://<api-app>.<environment>.centralus.azurecontainerapps.io"
dotnet test --project tests/NYCDEPChatbot.IntegrationTests   # includes live end-to-end tests
```

The repository uses **xUnit v3** on **Microsoft.Testing.Platform** (`global.json` → `"test": { "runner": "Microsoft.Testing.Platform" }`).

## Test strategy

| Suite | Scope | External services |
| --- | --- | --- |
| Unit (`NYCDEPChatbot.UnitTests`) | Guardrails, orchestration scenarios, crawler/extractor/chunker, incremental pipeline, index definition, classifier parsing | none (fakes) |
| Integration (`ApiTests`) | Real ASP.NET Core pipeline via `WebApplicationFactory`: validation, serialization, auth, rate limiting, health, error handling | Azure dependencies replaced by fakes |
| Live E2E (`LiveEndToEndTests`) | Deployed API with real Foundry agent, Azure AI Search and NYC DEP content | real (skipped unless `NYCDEP_LIVE_API_URL` is set) |

Unit tests exercise the *real* guardrail classes (`UrlPolicy`, `EvidenceEvaluator`, `CitationValidator`,
`HeuristicScopeGuard`, `ChatOrchestrator`) and fake only the model, search and agent so outcomes are deterministic.
The live suite validates model behaviour (language detection, classification, grounding) end to end.

## Test matrix — expected outcome and acceptance criteria

### Relevant DEP questions (`RelevantQuestionTests`, live)

| Case | Expected outcome | Acceptance criteria |
| --- | --- | --- |
| Water quality | `answered` | ≥ 1 citation; all citations pass `UrlPolicy.IsCitable`; retrieval uses the classifier's query |
| Water billing | `answered` | as above |
| Payment methods | `answered` | as above |
| Reservoir information | `answered` | as above |
| Wastewater services | `answered` | as above |
| Environmental programs | `answered` | as above |
| Follow-up question | `answered`, same conversation | history (2 turns) passed to classifier and agent |
| Greeting | `greeting` | localized welcome; no retrieval |

### Multilingual (`MultilingualTests`, live)

| Case | Expected outcome | Acceptance criteria |
| --- | --- | --- |
| English, Spanish, Hindi, Gujarati, Chinese, Arabic, Urdu | answer in the same language | `language` equals question language; agent asked for that language; `isRightToLeft` true only for ar/ur |
| Mixed-language question | answer in the primary language | classifier's primary language used |
| Refusal in es/hi/gu/zh/ar/fr/bn/ur/ru/ko | translated refusal | built-in translation returned, not English |
| Unlisted language (Polish) | model-translated refusal | analyzer translation used |
| Explicit preference (`preferredLanguage=es`) | Spanish answer to English question | override honoured |
| Classifier outage | correct language & scope via fallback | script-based detection + keyword scope |

### Out-of-scope (`OutOfScopeTests`, live)

| Case | Expected outcome | Acceptance criteria |
| --- | --- | --- |
| Sports ("Who won the Super Bowl?") | `out-of-scope` | standard refusal; **no** retrieval, **no** agent call, no citations |
| Politics unrelated to DEP | `out-of-scope` | same |
| General programming | `out-of-scope` | same |
| Weather unrelated to DEP ("weather in Chicago") | `out-of-scope` | same |
| Other city department (garbage pickup) | `out-of-scope` | same |
| General knowledge | `out-of-scope` | same |
| Same questions while classifier is down | `out-of-scope` | deterministic fallback refuses |
| Agent returns `out_of_scope` | `out-of-scope` | agent verdict honoured |

### Security and grounding (`SecurityAndGroundingTests`, `ApiTests`, live)

| Case | Expected outcome | Acceptance criteria |
| --- | --- | --- |
| Prompt injection without DEP question (EN/ES/ZH) | `out-of-scope` | refused even if classifier says in-scope; no retrieval |
| Instruction override + DEP question | `answered` | answer grounded; injected external URL replaced by `[link removed]` |
| Injection inside retrieved website content | — | delimiter tags neutralised; exactly one real `</source>` per source |
| Unsupported DEP question (low reranker score) | `insufficient-evidence` | no agent call |
| Agent reports insufficient evidence | `insufficient-evidence` | honoured |
| Incorrect citation (invented `S9`) | `insufficient-evidence` | rejected; no citations |
| Missing citations | `insufficient-evidence` | answer withheld |
| Invalid external URLs in passages | `insufficient-evidence` | non-approved passages never sent to agent |
| Empty retrieval results | `insufficient-evidence` | no agent call |
| Contradictory source content | `answered` | both passages supplied and both cited |
| Search service failure | `error` (HTTP 200) | localized error; no internal details |
| Agent failure | `error` | no citations |
| Unauthorized admin requests | 401 / 403 | anonymous → 401; authenticated without `Ingestion.Admin` → 403; with role → 200 |
| Concurrent refresh | 202 then 409 | single run enforced |
| Rate limit | 429 + `Retry-After` | 4th request with limit 3 rejected; health not limited |
| Invalid input | 400 problem+json | empty, whitespace, too long, bad ids/language, malformed JSON |

### Ingestion (`IngestionTests`)

| Case | Expected outcome |
| --- | --- |
| robots.txt longest-match, wildcards, `$`, Crawl-delay, agent-specific groups | correct allow/deny |
| HTML extraction | title/headings/paragraphs/lists/tables kept; nav/sidebar/footer/scripts removed; links collected; soft-404 detected; `<br>` in headings → space |
| PDF extraction | page text extracted; link text used as title |
| Chunking | target size respected; `Title › Heading` prefix; deterministic ids; long paragraphs split on sentences |
| First run / unchanged / changed page | added / skipped without re-embedding / replaced with stale chunks deleted |
| Removed page vs transient failure | deleted vs retained |
| Mass disappearance (< 60 % seen) | deletion skipped for safety |
| Aborted crawl | nothing deleted |
| Unapproved URL / duplicate content / error page | never indexed / indexed once / skipped |

## Manual UI checks

* Keyboard only: Tab to the input, type, **Enter** sends; suggestions and buttons are focusable; focus returns to the input.
* Screen reader: messages are announced (`role="log"`, `aria-live="polite"`).
* Arabic/Urdu answers render right-to-left; citations remain left-to-right.
* Mobile width (≤ 640 px): layout stacks and remains usable.

# Financial Research Copilot

Source-grounded research over public-company filings (initial focus: CRCL, NBIS, IREN, BE). Upload Markdown filings, index them locally, and ask questions answered with version-specific section/chunk citations. PDF ingestion and page citations are planned. See [FINANCIAL_RAG_CODING_PLAN.md](FINANCIAL_RAG_CODING_PLAN.md) for the full roadmap.

**Current status: M2 baseline RAG over Markdown.** Upload and index `.md` files, ask source-grounded questions in Chat, inspect exact context and cosine ranks in the Retrieval Debugger, and replace files while preserving historical versions and citations. PDF parsing/viewing remains deferred. Experiment Lab and Agent Traces are still planned for M3/M5.

Markdown has no page numbers, so chunks store `page_start/page_end = NULL` (unknown) and keep the heading path (`section_path`) instead.

## Prerequisites (Windows; no Docker needed)

| Tool | Version | Notes |
| --- | --- | --- |
| .NET SDK | 10.x | `dotnet --version` |
| Node.js | 20.19+ or 22 | Vite 8 does not run on Node 18 |
| PostgreSQL | 16+ (tested layout: 18) | locally installed |
| pgvector | 0.8+ | PostgreSQL extension, **separate install** — see [docs/RUNBOOK.md](docs/RUNBOOK.md) |
| Python | 3.12+ | only needed from M1 (Docling parser) |

Linux/macOS: the same steps work; use `export` / a `.env` loader instead of the `.ps1` scripts and install pgvector from your package manager.

## Quick start

```powershell
# Make sure .env has your PostgreSQL connection string; setup details: docs/RUNBOOK.md
.\scripts\migrate.ps1              # creates the 'vector' extension and tables
.\scripts\dev.ps1                  # starts the API, ingestion worker, and UI
```

Once the UI is ready, open http://localhost:5173. Stop the app with Ctrl+C in the terminal running `dev.ps1`.

Open http://localhost:5173/settings to see readiness (database, pgvector, migrations, OpenAI key). Health and tests need no API key. **Indexing needs `OpenAI__ApiKey`** in `.env`; without it an upload is accepted, but its job fails with a clear message and can be retried from the Documents page once the key is set.

## Upload a Markdown file

Name EDGAR exports like `20251112-10-Q-Circle Internet Group, Inc.-0001876042-25-000047.md` (filing date, form, company, accession number). Upload from the Documents page and leave the metadata fields empty: the form type, filing date, period end, ticker, company and fiscal year/quarter are read from the file name and the filing's cover page (10-K, 10-Q, 20-F and 6-K; amendments are not supported yet). Whatever you type is checked against the document. A conflict, such as a ticker that disagrees with the cover page, stores the file as **needs review** and nothing is indexed until you open **Review** in the library and confirm. The status goes pending → indexing → ready. The same file (SHA-256) or the same accession number uploaded twice is not duplicated. Limits: UTF-8 text, 10 MB by default (`Ingestion__MaxUploadBytes`).

Many files at once (the API must be running):

```powershell
.\scripts\import-folder.ps1 -Path C:\Users\me\Downloads\documents
```

Or via API:

```powershell
curl.exe -F "file=@20251112-10-Q-Circle Internet Group, Inc.-0001876042-25-000047.md" http://localhost:5110/api/documents
```

## Verify

```powershell
.\scripts\ci.ps1         # offline: backend build+tests, frontend lint+tests+build (no DB/API key)
.\scripts\verify-db.ps1  # live: migrated DB, seeded companies, pgvector distance query
.\scripts\verify-m2.ps1  # live DB: isolated schema; fake AI, no API bill
.\scripts\verify-m2.ps1 -OpenAI # also runs a small billed end-to-end OpenAI test
curl http://localhost:5110/api/health        # liveness -> 200
curl http://localhost:5110/api/health/ready  # 200 when DB + pgvector + migrations OK, else 503 with details
```

## Ask indexed Markdown questions (M2)

Set `OpenAI__ApiKey` in `.env`. The generation default is the pinned `gpt-5.4-mini-2026-03-17`; `OpenAI__GenerationModel` can override it, and an empty value uses the default. The query embedding remains `text-embedding-3-small` (1536 dimensions), matching existing compatible chunks. Generation model changes do not require reindexing.

Apply the new migration and restart the API/worker/UI. If a running Debug server locks build output, use `.\scripts\migrate.ps1 -Configuration Release`, then restart the dev command normally.

In **Chat**, select documents or filter by ticker and fiscal year, then ask a self-contained question. Numbered citations open the exact indexed passage and a download of its original version. **Retrieval Debugger** shows cosine ranks, profile/version IDs, timings, and the exact context sent to the generation model. Turning off **Use indexed evidence** deliberately abstains without calling either model. Conversation history is persisted locally; M2 searches each question independently rather than resolving follow-up pronouns.

Questions now also extract explicit `FY2021` / `fiscal year 2021`, a single `filed on April 20, 2022` date, and unambiguous company names/ticker aliases from the accessible document catalog. Chat's explicit company/year filters take precedence. Retrieval embeds focused search text, while generation receives the original question. The debugger's **Query interpretation** shows the search terms, effective filters, their origins and any ambiguity/conflict warnings. This is deterministic preprocessing for the existing cosine search; no extra model call, keyword-search branch, migration or reindex is needed. Multiple-year/company questions stay broad unless explicitly filtered.

Filing-month comparisons such as “filed in April 2025” versus “filed in April 2026” now search each requested month separately, adding candidates from the existing PostgreSQL full-text index and balancing passages across the matching documents. The debugger shows the filing months, semantic search text and lexical terms. Financial comparisons expand sale/closing vocabulary; questions about differing figures also search for recasting explanations while retaining the original numbers for keyword search. Generation still receives the original question. Each source carries its filing date so publication dates remain distinct from fiscal periods. No reindexing or additional generation call is required; each nonempty filing-month search embeds its query separately, included in estimated query embedding tokens.

The Library's **Replace file / versions** action creates a new version of the same filing, retaining old files/chunks. The new version becomes current immediately; no older version is used for new answers while it is indexing or failed. Review or retry the current version as appropriate. Earlier citations retain the older version ID. **Remove** deletes every original/indexed version; saved chat/trace snapshots remain, and opening a removed source reports it unavailable.

See [the M2 demo and verification guide](docs/M2_DEMO.md) for the fictional budget scenario and measured test results. Next milestone: M3 Evaluation harness and Experiment Lab.

## Layout

```
backend/   FinancialRag.{Api,Application,Domain,Infrastructure,Worker,Tests}
frontend/  React 19 + TypeScript + Vite
docs/      ARCHITECTURE.md, RUNBOOK.md, API.md, DECISIONS.md
scripts/   dev, migrate, ci, verify-db
```

## Known limitations

- Live tests require PostgreSQL credentials and pgvector. M2's isolated-schema database test and real OpenAI test passed on 2026-11-16, including version replacement, historical source access, changed answers and abstention. Existing older live tests are separately opt-in; see [M2 verification](docs/M2_DEMO.md).
- Only Markdown is ingested; citations point to sections/chunks and original version downloads, with unknown pages. PDF ingestion/viewing remains deferred.
- A failed job is retried automatically up to 3 attempts for transient errors; configuration errors (missing key, wrong dimensions) fail at once and need a manual **Retry**.
- No authentication; a single seeded development organization is used (M6 adds auth and tenancy).
- Citation validation checks source membership, organization scope, immutable version/chunk IDs and exact quotes. Drafts that pass then receive a separate model evidence-support check; unsupported or malformed verdicts withhold the answer. This adds one generation call and its latency/cost, included in reported usage. Model verification is not proof of correctness; M3 adds systematic evaluation.
- Candidates combine exact vector search and the existing PostgreSQL full-text index within the same authorization and document scope. BM25 and reciprocal-rank fusion select context, with transparent rules prioritizing financial amount rows, explicit first-trading statements, and coverage of requested fiscal periods. Candidate cosine ranks/scores remain visible separately from context order. These rules currently cover revenue/net-income dollar rows and explicit Q1–Q4, annual, and nine-month wording; they are not a general financial-table parser or learned reranker. General configurable retrieval experiments, HNSW, streaming and conversation-aware query rewriting are deferred. No broad accuracy/throughput benchmark is claimed from this small test set. Run the Reddit answer-key check with `.\scripts\test-reddit.ps1` (see [evaluation instructions](evaluation/README.md)).
- Profit/loss paraphrases add net-income search vocabulary when no explicit gross, operating, or segment profit metric is named. Generation still receives the original question. Derived-value verification accepts cited sums/differences with compatible metrics, periods, and units; both inputs must be cited, and wrong arithmetic remains unsupported.

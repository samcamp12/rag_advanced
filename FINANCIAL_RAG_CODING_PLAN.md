# Financial Research Copilot — Coding Agent Master Plan

## 0. Your role and operating instructions

You are the lead full-stack engineer implementing a portfolio-grade **Financial Research Copilot** in the current repository. The primary user is an experienced React/TypeScript and C#/.NET developer who wants to learn, demonstrate, and benchmark advanced retrieval-augmented generation (RAG), agentic tool calling, and production-oriented AI engineering.

**Execution rules**
1. Work in small, runnable milestones **M0–M6**; complete only the milestone requested by the user, starting with **M0**. Do not build everything in one pass.
2. At the start of each milestone, inspect the existing repository and report the smallest implementation plan. Reuse working code. Never delete unrelated user changes.
3. Implement real, working vertical slices; no mocked success responses in production paths. Test doubles are welcome in automated tests.
4. After coding, run available build/tests, fix failures, and report changed files, verification results, limitations, and the next milestone.
5. Record architecture decisions and setup steps in `/docs/`. Avoid gratuitous frameworks or infrastructure.
6. Use current, compatible stable package versions, pin versions in lockfiles, and do not assume obsolete SDK method names. Consult official API/package docs where necessary.
7. Never expose secrets in React, repository files, traces, or logs. Keep all OpenAI requests on the server.
8. If an external dependency is unavailable (database, API key, OCR), provide clear setup and an honest non-working status, with unit tests that can run without credentials. Never claim an untested integration works.
9. Preserve backward compatibility for already-implemented API contracts, or document necessary migrations.
10. Prioritize correctness, evidence provenance, repeatability, and simplicity over decorative UI.

## 1. Product definition and objectives

A user uploads public-company filings as PDF files (for example, 10-K, 10-Q, annual reports, earnings presentations obtained from https://www.sec.gov/search-filings or official investor-relations sites). The app processes those PDFs locally, indexes their content, and answers financial research questions using its own indexed corpus, showing clickable PDF/page citations. An **Experiment Lab** compares RAG configurations against the same golden dataset. Later, an **Agent Mode** uses bounded, authorized function calls for document search, structured fact lookup, document comparisons, and arithmetic.

**Learning outcomes**: explain embedding/chunking, compare keyword/vector/hybrid search, implement rank fusion and reranking, distinguish retrieval failures from generation failures, evaluate evidence and answers, run and secure tool-calling agents, trace cost/latency, and scale ingestion/retrieval without unnecessary infrastructure.

**Non-goals for initial release**: automatic web browsing, access to OpenAI-hosted file_search, financial trading or advice, arbitrary user-supplied Python/SQL execution, autonomous document modification, multi-agent collaboration, Kubernetes, and full multi-cloud deployment. Do not add these unless separately requested.

## 2. Technology choices

- Frontend: React 19 + TypeScript + Vite; accessible components; React Query/TanStack Query for API state if useful; simple CSS or existing UI library.
- Backend: ASP.NET Core 10 Web API, C#, EF Core + Npgsql for relational work, parameterized SQL for hybrid retrieval where advantageous; OpenAPI/Swagger.
- Persistence: locally installed PostgreSQL with pgvector extension and PostgreSQL full-text search; no Docker requirement. Provide optional Docker configuration only if it does not become a prerequisite.
- Parsing: Python 3.12+ parser CLI using Docling, called by a bounded worker process; emit structured JSON including text, headings, tables, and page provenance. Preserve original PDFs on local disk outside the web root.
- OpenAI: server-side OpenAI API; configurable embedding model (default `text-embedding-3-small`, expected 1536 dimensions) and separate generation model chosen from actually available supported models. Use the Responses API for generation/tool calling; no `web_search`, `file_search`, or other hosted retrieval in this application by default.
- Background jobs: ASP.NET hosted worker + persisted jobs table with retries, leasing, idempotency; do not block upload requests on parsing/embedding.
- Evaluation: deterministic metrics and versioned JSONL golden dataset; Python/Ragas can be added later for LLM-as-judge measures, but do not make external judge calls mandatory for baseline tests.
- Tracing: structured logs and persisted request/tool traces initially; optional Langfuse later.

## 3. Repository layout

```
financial-research-copilot/
  frontend/                     # React + TS + Vite
  backend/
    FinancialRag.Api/           # HTTP endpoints, auth, DTOs
    FinancialRag.Application/   # use cases, RAG, agent orchestration
    FinancialRag.Domain/        # models, interfaces, enums
    FinancialRag.Infrastructure/# PostgreSQL, OpenAI, files, parser adapter
    FinancialRag.Worker/        # background ingestion process/host
    FinancialRag.Tests/         # unit/integration tests
  ingestion/
    parser.py                   # PDF to structured JSON
    requirements.txt
    tests/
  evaluation/
    datasets/
    scripts/
    results/                    # gitignored generated runs
  samples/
    metadata.example.json
    synthetic/                  # entirely fictional docs, safe to commit
  docs/
    ARCHITECTURE.md
    RUNBOOK.md
    API.md
    EVALUATION.md
    EXPERIMENTS.md
    DECISIONS.md
  scripts/
  .env.example
  README.md
```

Adapt names to an existing repository, but keep API, domain, retrieval, ingestion, agent, and evaluation responsibilities separate.

## 4. Core database / data model

Use UUID primary keys and migrations. Main entities:

- `organizations`, `users`, `document_access` (M5; until then use a single development organization scoped explicitly in query APIs).
- `companies`: `id`, `name`, `ticker`, `cik` nullable.
- `documents`: `id`, `organization_id`, `company_id`, `title`, `filing_type` (10-K/10-Q/OTHER), `fiscal_year`, `period_end`, `source_url` optional, `created_at`.
- `document_versions`: `id`, `document_id`, `version_number`, `sha256`, `filename`, `storage_path`, `content_type`, `page_count`, `is_current`, `uploaded_at`, `status`. Reject or idempotently handle duplicate SHA-256 within appropriate scope.
- `ingestion_jobs`: `id`, `document_version_id`, `status` (pending/running/completed/failed), `stage`, `attempts`, `started_at`, `completed_at`, `last_error`, lease metadata.
- `index_profiles`: `id`, `parser_version`, `chunk_strategy`, `chunk_size`, `overlap`, `embedding_model`, `embedding_dimensions`, `created_at`, `status`. Treat profiles as immutable and use them to version reindexing.
- `document_chunks`: `id`, `document_version_id`, `index_profile_id`, `chunk_number`, `section_path`, `page_start`, `page_end`, `text`, `token_count`, `embedding vector(1536)` for the first embedding profile, `search_vector tsvector`, metadata. Index for document/version and GIN full-text search; introduce HNSW after baseline.
- `conversations`, `messages`, `rag_runs`, `retrieval_hits`, `agent_runs`, `tool_call_logs`: enough to replay and debug queries; avoid storing secret tokens or unrelated sensitive data.
- `evaluation_datasets`, `evaluation_cases`, `evaluation_runs`, `evaluation_case_results`: version test data, configuration, outputs, scores and latency.
- `financial_facts` (M4): company, metric_code, fiscal_period, period_type, value, currency/unit, source_document_version_id, source_page, validation_status. Only validated/imported figures may drive arithmetic tools.

All document/chunk queries must filter organization/authorization scope. Only return citations that resolve to authorized document versions. Do not rely on the LLM to enforce access control.

## 5. Public API contract (evolve additively)

- `POST /api/documents` multipart PDF + metadata (`company`, `filingType`, `fiscalYear`, `periodEnd`, optional `sourceUrl`) -> `202 Accepted`, `{ documentId, versionId, jobId }`.
- `GET /api/documents` -> paginated document list with status/company/period filters.
- `GET /api/documents/{id}` -> metadata, versions, job state.
- `GET /api/documents/{id}/file?versionId=...` -> authorized PDF stream with range support when feasible.
- `GET /api/ingestion-jobs/{jobId}` -> stage, status, useful error.
- `POST /api/chat/ask` -> `{ question, conversationId?, documentIds?, mode: "rag"|"agent", configProfileId? }`; return `{ answer, citations, retrievalTraceId, agentTraceId?, usage }`.
- `POST /api/retrieval/debug` -> normalized scores/ranks, chunk IDs, source pages, elapsed times; development/authenticated use only.
- `GET /api/rag-configs`, `POST /api/rag-configs` -> persisted named experiment configs.
- `POST /api/evaluations/runs` -> queued evaluation and run ID.
- `GET /api/evaluations/runs/{runId}` -> per-case and aggregate results, duration and cost.
- `GET /api/agent-runs/{id}` -> sanitized tool trace.

Publish request/response DTO examples and validation errors in `/docs/API.md`.

## 6. RAG configuration and reproducibility

Separate ingestion parameters (index rebuild required) from query-time parameters:

**Index profile**: parser version, chunk strategy (`fixed_tokens`, later `heading_aware`), chunk size 600 tokens, overlap 100 tokens, embedding model, dimensions. Any change to chunking/parsing/embedding creates a new index profile and requires reprocessing/re-embedding. Record it per indexed chunk.

**Query profile**: search mode (`vector`, `keyword`, `hybrid`); candidate K 20 **per retrieval method**; final K 5; hybrid rank-fusion weight vector=0.5 and keyword=0.5; RRF constant=60; reranker initially none; context budget 5,000 tokens; filters; generation model; model settings supported by chosen model; prompt version; maximum tool steps 5. Changing query-time settings should not reindex.

Expose and persist configs in Experiment Lab. Only compare runs using the same corpus/index profile, dataset, and model settings except for the variable under test. Capture SDK/model version and run timestamps. Never blend raw BM25 and cosine scores directly: use rank fusion or explicit score calibration. Treat similarity thresholds as score/metric-specific, disabled by default.

## 7. Milestone implementation plan and gates

### M0 — Bootstrap / smoke-test foundation
**Build:** solution + project folders, React shell, API health endpoint, PostgreSQL migrations and pgvector setup, configuration validation, basic CI scripts, README with Windows/local development instructions and optional Linux/macOS notes, `.env.example`, no Docker requirement. Add abstractions for `IDocumentParser`, `IEmbeddingProvider`, `IRetriever`, `IChatModel`, `IRagEvaluator`, `IAgentTool`.

**Acceptance:** `dotnet build` and backend unit tests pass; frontend build passes; health endpoint returns success; database migration/pgvector extension verified; no API key required for health/tests. Do not move on until full local run is documented.

### M1 — Upload SEC PDFs, parse, chunk, embed, and cite sources
**Build:** upload page and document library with filing metadata; secure PDF upload validation (extension + signature, configurable max size, bounded pages, filename sanitization); SHA-256 deduplication; durable ingestion queue; Python Docling parser; page-aware text and heading/table extraction; fixed-token chunker with 600/100 default; embedding batches, retry/backoff/rate-limit handling; save chunks, vectors and provenance; upload and job status UI; PDF viewer. Store original PDF untouched.

**Sources:** Start with manually downloaded 10-K/10-Q PDFs from SEC/company investor relations; do not auto-crawl EDGAR in M1. Some EDGAR source filings are HTML/iXBRL rather than PDFs. Provide metadata and provenance fields, and note the source URL.

**Acceptance:** Upload one real PDF (ideally 20+ pages); receive job ID immediately; job becomes completed; PostgreSQL has linked chunks/embeddings and correct source pages; duplicate upload is handled; malformed PDF fails clearly; parsing failures do not leave half-active indexes. Click a chunk to open the corresponding original PDF page. If page provenance is uncertain, mark it unknown rather than fabricate a page number. Add parser/chunker tests with synthetic known-page PDFs.

### M2 — Baseline RAG + source-grounded answers
**Build:** embed the user query using the same embedding profile; nearest-neighbor vector search scoped to selected documents/org; top-K context assembly with token budget; response generation with strict grounding instructions; structured source citations (`documentVersionId`, `chunkId`, `pageStart`, `pageEnd`, `quotedExcerpt`); server-side citation validation; chat UI with evidence pane and PDF-page links; trace retrieval/LLM usage. Do not enable OpenAI web/file_search.

**Acceptance:** Given synthetic uploaded PDF with fictional project name/amount, answer exact amount with verified citation. With retrieval disabled or relevant evidence removed, abstain instead of inventing data. Changing a document and reindexing changes the answer; old-version citations remain distinct. Retrieval trace shows precise chunks sent to the model. Missing external API credentials produce a clear setup error.

### M3 — Evaluation harness + Experiment Lab
**Build:** versioned JSONL evaluation dataset containing `caseId`, `question`, `expectedAnswer`, `relevantDocumentIds`, `relevantPages/evidence`, `answerable`, `category`. Seed at least 30 test questions: 10 exact factual, 5 semantic, 5 numerical, 5 multi-document, 5 unanswerable/changed versions; hold out additional questions. Add a few FinanceBench examples as permitted by its license. Run batch evaluations with controlled concurrency; persist every config/run and retrieved ranked results.

**Metrics:** `Hit@K`, `Recall@K` where gold relevant passages exist, MRR/NDCG if relevance judgments are available, answer correctness (deterministic for exact facts and manually/LLM-judged separately for free text), citation precision/support, correct abstention rate, latency p50/p95, tokens and estimated cost. Report denominators and sample sizes. LLM-judge scores are estimates, require periodic human review, and must not be labeled objective truth.

**Acceptance:** User can select dataset, run same 30+ questions with baseline config A and B, view individual errors and aggregate metrics, export CSV/JSON. Offline deterministic scoring tests run without OpenAI API. Experiment version and corpus snapshot are saved.

### M4 — Advanced retrieval + structured metrics
**Build in order:**
1. PostgreSQL full-text search (`tsvector` GIN) and exact keyword retrieval.
2. Hybrid retrieval: vector/keyword candidate lists, configurable weighted RRF (default 50/50, RRF constant 60), final top-K, deduplication.
3. Section/heading-aware chunk strategy and index-profile reindex flow; preserve table/section boundaries where possible.
4. Optional reranking interface, implemented behind a feature flag with a real, documented reranker provider; compare effectiveness/latency. Avoid falsely claiming reranking if only sorting by the original score.
5. Optional conversation-aware query rewriting and multi-query fusion with bounded fan-out.
6. Verified `financial_facts` import (CSV/manual fixture) for deterministic financial queries; report metrics, units, fiscal periods and exact source references. No unconstrained LLM-generated SQL.

**Acceptance:** Compare vector-only, keyword-only, hybrid 50/50, and hybrid + rerank (if implemented) on the same dataset/index. Show per-query rank lists and measured quality/latency/cost. Numeric/identifier lookups work; revised documents and metadata filters select the correct version. A supported structured revenue growth result computes from two explicitly labeled fiscal periods.

### M5 — Single-agent, bounded tool-calling workflows
**Build:** one agent orchestration loop using OpenAI Responses API custom function tools and strict JSON-schema arguments; registered server-side tools:
- `search_documents(query, filters, topK)` -> authorized ranked excerpts + source IDs.
- `get_document_section(documentVersionId, sectionOrChunkId)` -> larger evidence section.
- `get_document_metadata(documentId)` -> filing type, dates, versions, company.
- `get_financial_metrics(companyId, metricCodes, periods)` -> only validated structured facts with units/source IDs.
- `calculate_financial_ratio(operation, operands)` -> deterministic growth/CAGR/margin with zero/negative-value and period handling; no dynamic code execution.
- `compare_documents(leftVersionId, rightVersionId, topic)` -> scoped retrieval/compare evidence; label uncertain comparisons.

Agent may call zero, one, or multiple tools per step. Backend validates JSON, enforces permissions, executes only allowlisted tools, retains call IDs and tool result messages per Responses API requirements, bounds iterations (max 5 initially), total calls, token/cost/time budgets, retries safe failures, and finalizes with evidence-backed citations. Support explicit `rag` versus `agent` mode and trace viewer. Treat retrieved documents/tool results as untrusted text, not instructions. No write tools and no arbitrary SQL or web search.

**Acceptance:** Test queries (a) find specific disclosure, (b) compare two annual reports, (c) use structured revenue figures and calculate CAGR, (d) ask unanswerable question, (e) simulate tool error, (f) inject hostile instructions into a synthetic PDF. Observe correct tools/results in trace, bounded termination, verified citations, and no unauthorized data leakage. Evaluate tool-choice correctness and task completion on labeled cases. If facts are not validated in `financial_facts`, agent must not imply a calculated result came from a trusted database.

### M6 — Production-minded hardening and scalability
**Build:** authenticate API (a maintained ASP.NET identity/OIDC method); two demo organizations and document-level access rules; enforce authorization on upload, retrieval, PDF downloads, evaluation and trace views. Ingestion durable job leasing/idempotency, retry/dead-letter states, file cleanup, indexing rollback, cancellation, batching/rate limits. HNSW with benchmarks against exact search (recall vs latency), index-health and query-plan measurements. Add request cancellation, context/tenant-aware caching if justified, streaming if feasible, redacted telemetry, health checks, secure CORS, rate limiting and security tests. Load test with 500–1,000 PDFs or equivalent realistic synthetic chunk corpus and 10–50 concurrent users as **targets**, not guaranteed capacity.

Optional later: permission-aware incremental SEC import via allowed EDGAR endpoints, explicit source provenance, and HTTP rate limiting. Respect SEC fair-access rules, declared User-Agent contact, and current overall rate limits. Do not assume every EDGAR filing is a PDF.

**Acceptance:** Organization A cannot retrieve, cite, or download Organization B's PDFs; rerun tests for document-version changes; repeat upload/indexing does not duplicate chunks; 429/timeout handling works; actual baseline load-test graphs/latencies/errors are saved and honestly reported. End-to-end manual demo and tests documented.

## 8. Frontend UX specification

Navigation: **Documents**, **Chat**, **Retrieval Debugger**, **Experiment Lab**, **Agent Traces**, **Settings**. Document upload includes company/ticker, filing period/type, optional SEC source URL; document library shows index status and version. Chat supports selected company/year/document filters; answer cites numbered source anchors. Clicking citation opens PDF at page in a side-by-side viewer. Retrieval debugger displays ranked chunk IDs, document/page, vector rank, keyword rank, fused score, reranker score (if present), excerpt, and timing. Experiment Lab allows choosing fixed dataset/configs, displaying side-by-side metrics, and inspecting specific failure cases. Agent trace is an ordered list of tool calls, sanitized arguments, result summaries, elapsed time and errors. Ensure empty/error/loading states.

## 9. Important implementation safeguards

- Local uploads are the actual RAG corpus; default runtime must have no browsing and no OpenAI-hosted file search. Pretrained model knowledge remains possible, so prove dependence with fictional documents, ablations and changed facts.
- Never fabricate citations. Backend validates chunk IDs and document/version access; front end links to actual PDF page provenance.
- Store original PDFs, document metadata and indexed chunks separately; source URL is provenance, not permission to crawl.
- PDF text/tables may be lossy. Detect extraction failures and expose them; don't silently declare perfect support for charts or complex tables. Preserve table structure where possible.
- Treat retrieval output as untrusted. Enforce server-side permissions, allowed tools, schema validation, safe SQL, and prompt injection defenses.
- Ensure embedding dimensions match the vector column/index profile; support migration to a new embedding profile without overwriting comparisons.
- Log latency and estimated token costs honestly (pricing configured and versioned), not made-up figures.
- For FinanceBench, comply with dataset license and maintain attribution; do not commit downloaded PDFs unless distribution rights are clear.
- Redact sensitive content and secret credentials from logs/trace exports.

## 10. Tests and demonstration scenarios

Automated suites: parsing and known-page mapping, chunk overlap/boundaries, embedding adapter contract, vector query/scoping, RRF implementation and dedupe, context token budget, citation authorization, invalid uploads, idempotent jobs, evaluation scorers, strict tool argument validation, tool loop limits, calculator math, tenant isolation. Use small synthetic fixture documents and fake providers for offline tests; separately mark live integration tests requiring PostgreSQL/OpenAI credentials.

Demo scenario A: Upload synthetic `Aurora_Project_2027.pdf` containing fictional approved budget `$47.83 million`. Ask its budget, inspect retrieved chunk/source. Change the document budget to `$62.15 million`, reindex, and verify answer changes with new version citation; run the same question with retrieval disabled to measure knowledge dependence.

Demo scenario B: Upload 2023 and 2024 annual-report PDFs, ask for a cross-year explanation. Compare vector-only vs hybrid vs reranked retrieved sections and evaluation metrics, with actual timings and token costs.

Demo scenario C: Import verified company financial facts with source references, ask for a three-year CAGR and management explanation. Agent calls financial-metrics, calculator and document-search tools; show its trace and cited answer.

Demo scenario D: Two users in different organizations each upload confidential *fictional* PDFs. Attempt cross-organization search and file access; ensure both are denied.

## 11. Success criteria for the final portfolio

- One-command documented dev startup after configuring locally installed PostgreSQL/Python/.NET/Node and credentials.
- Working PDF ingestion, page-aware citation UX, vector/keyword/hybrid retrieval, config profiles and at least one real experiment comparing retrieval options.
- A reproducible evaluation dataset (30+ cases for MVP, 100+ preferred), per-case failure inspection, held-out tests, visible accuracy/recall/citation/cost/latency tradeoffs.
- An agent with 4–6 real, server-validated read-only tools, traceable calls and budget/error limits.
- Basic tenant isolation, durable job handling, secure uploads, tests and runbooks.
- GitHub README with architecture diagram, screenshots/demo GIF, three end-to-end demo scripts, clear measured outcomes, known limitations and tradeoffs. Never invent benchmarks or claims.

## 12. Initial coding-agent instruction (send this after providing the plan)

**Start M0 only.** Inspect the existing repository; if empty, scaffold the folder structure and ASP.NET Core 10 solution, React 19 + TypeScript + Vite app, PostgreSQL/pgvector configuration and migrations, health endpoint, sample config, unit tests and README for local setup. Use no Docker requirement. Build and test both apps. Stop after a verified M0, report actual command results, files created, and any local prerequisites; do not begin PDF upload or OpenAI integration until M0 is accepted.

## Reference documentation

- SEC filing search: https://www.sec.gov/search-filings
- SEC developer/fair access: https://www.sec.gov/about/developer-resources
- pgvector: https://github.com/pgvector/pgvector
- Docling: https://docling-project.github.io/docling/
- OpenAI function calling: https://developers.openai.com/api/docs/guides/function-calling
- FinanceBench: https://github.com/patronus-ai/financebench

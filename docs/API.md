# API

## `GET /api/health`
Liveness. No dependencies. `200 {"status":"ok","service":"FinancialRag.Api"}`.

## `GET /api/health/ready`
Readiness. `200` when database reachable, `vector` extension installed and no pending migrations; otherwise `503`. Body in both cases:

```json
{
  "ready": false,
  "checks": [
    { "name": "database", "healthy": true, "detail": "Connected." },
    { "name": "pgvector", "healthy": false, "detail": "pgvector is not installed on the PostgreSQL server. See docs/RUNBOOK.md." },
    { "name": "migrations", "healthy": true, "detail": "All migrations applied." },
    { "name": "openai", "healthy": false, "detail": "OpenAI API key not configured (required to index documents)." }
  ]
}
```

`openai` is informational and never affects `ready`. OpenAPI document: `/openapi/v1.json` in Development.

## Markdown documents and ingestion

### `POST /api/documents`
`multipart/form-data`: `file` (required, `.md`/`.markdown`, UTF-8, at most `Ingestion:MaxUploadBytes`). Everything else is optional and, when omitted, detected from an EDGAR-style file name (`20251112-10-Q-Company Name-0001876042-25-000047.md`) and the filing's cover page: `ticker`, `companyName` (only for a company not yet known), `title`, `filingType` (`10-K`, `10-Q`, `20-F`, `6-K` or `OTHER`), `filingDate` and `periodEnd` (`yyyy-MM-dd`), `fiscalYear`, `sourceUrl` (http/https). Values you send are checked against the document.

- `202 Accepted` with `Location: /api/ingestion-jobs/{jobId}` and `{ "documentId", "versionId", "jobId", "issues" }`. `issues` are non-blocking notes (`{ field, code, severity: "info"|"warning", message }`). Parsing and embedding run in the worker, not in the request.
- `202 Accepted` with `Location: /api/documents/{documentId}` and `{ "documentId", "versionId", "jobId": null, "needsReview": true, "issues" }` when a metadata conflict (`severity: "blocking"`) was found. The file is stored but not queued until `confirm-metadata`.
- `200 OK` with the same ids plus `"duplicate": true` when identical bytes (SHA-256) or the same accession number were already uploaded in this organization.
- `400` validation problem: `{ "errors": { "file": ["Only Markdown files (.md, .markdown) are supported."] } }`.
- `413` when the file exceeds the size limit.

### `POST /api/documents/{id}/confirm-metadata`
JSON body, every field optional (omitted fields keep the stored or proposed value): `{ "ticker", "companyName", "filingType", "filingDate", "periodEnd", "fiscalYear" }`. Resolves a document whose current version is `needs_review`: applies the values (marked `user-confirmed`), records the cover page's ticker and company name as aliases of the chosen company, derives the fiscal year/quarter unless `fiscalYear` is given, and queues indexing.
`202` `{ documentId, versionId, jobId }`; `400` validation problem (for example an unknown ticker without `companyName`); `404`; `409` when the document is not waiting for review.

### `GET /api/documents`
Query: `ticker`, `status` (`needs_review|pending|indexing|ready|failed`), `filingType`, `fiscalYear`, `page`, `pageSize` (max 100). Returns `{ items, page, pageSize, totalCount }`; each item has `filingDate`, `periodEnd`, `fiscalYear`, `fiscalQuarter`, `accessionNumber`, `tickerAsFiled`, `companyNameAsFiled`, `metadata` (`sources` per field, `issues`, `proposedTicker`, `proposedCompanyName`, `confirmedAt`), the current version, its chunk count and its latest job. `ticker`/`companyName` are `null` while a document's company is unresolved.

### `GET /api/documents/{id}` and `GET /api/documents/{id}/chunks?versionId=&page=&pageSize=`
Metadata with all versions and jobs; indexed chunks (`chunkId`, `chunkNumber`, `sectionPath`, `pageStart`/`pageEnd` (`null` for Markdown), `tokenCount`, `text`). Embeddings are never returned.

### `GET /api/documents/{id}/file?versionId=`
The original uploaded file, byte for byte (`X-Content-Type-Options: nosniff`, range requests supported).

### `DELETE /api/documents/{id}`
Permanently removes the document, all versions and original files, ingestion jobs, and indexed chunks (including embeddings). Shared company records and index profiles are retained. Returns `204` on success, `404` for an unknown document in the current organization, or `409` while any version or job is pending or indexing. The Library's **Remove** action asks for confirmation and refreshes the list after success.

### `GET /api/ingestion-jobs/{jobId}` and `POST /api/ingestion-jobs/{jobId}/retry`
Job `status` (`pending|running|completed|failed`), `stage` (`parsing|chunking|embedding|saving`), `attempts`, `lastError`. Retry re-queues a failed job (`202`); jobs in other states are returned unchanged.

## M2: versioned Markdown answers

### `POST /api/documents/{id}/versions`

Multipart `file`, with the same extension/UTF-8/size limits as upload. The existing logical document's title/company/filing/period metadata is retained. Detected conflicts require uploading a separate document. Creates a new current version and job while retaining older files/chunks. New queries have no fallback to the older version while the replacement indexes.

Returns `202 { documentId, versionId, jobId, issues }`; `200 { documentId, versionId, jobId, duplicate: true }` for identical current content; `400` validation problem; `404` outside current organization/not found; `409` for active indexing/review, content already in another document/older version, or a concurrent duplicate. `GET /api/documents/{id}` already returns all versions; download any original through `file?versionId=...`.

### `POST /api/chat/ask`

```json
{
  "question": "What is the approved budget for Project Aurora-ZX71?",
  "conversationId": null,
  "documentIds": ["11111111-1111-1111-1111-111111111111"],
  "mode": "rag",
  "retrievalEnabled": true,
  "ticker": "CRCL",
  "fiscalYear": 2027
}
```

Only `question` is required (1–4000 characters). Omitted/empty `documentIds` means every ready current document matching other filters; at most 100 distinct valid IDs may be selected. Unknown/out-of-scope document IDs or conversations return `404`, not an expanded search. Only `rag` is implemented; `agent` and non-null `configProfileId` return `400`. Tickers are at most 16 characters and fiscal years 1900–2200. Conversation IDs group persisted independent turns; history is not injected into the answer prompt. `retrievalEnabled=false` abstains without calling OpenAI.

`200` body:

```json
{
  "conversationId": "22222222-2222-2222-2222-222222222222",
  "retrievalTraceId": "33333333-3333-3333-3333-333333333333",
  "answer": "The approved budget is $47.83 million. [1]",
  "abstained": false,
  "abstentionReason": null,
  "claims": [{ "text": "The approved budget is $47.83 million.", "citationNumbers": [1] }],
  "citations": [{
    "number": 1,
    "documentId": "11111111-1111-1111-1111-111111111111",
    "documentVersionId": "44444444-4444-4444-4444-444444444444",
    "chunkId": "55555555-5555-5555-5555-555555555555",
    "pageStart": null, "pageEnd": null,
    "quotedExcerpt": "The approved budget for Project Aurora-ZX71 is $47.83 million.",
    "title": "Fictional Aurora budget", "filename": "Aurora_Project_2027_v1.md",
    "versionNumber": 1, "sectionPath": "Approved budget"
  }],
  "usage": {
    "model": "gpt-5.4-mini-2026-03-17",
    "inputTokens": 600, "outputTokens": 120,
    "estimatedGenerationCostUsd": 0.00099,
    "pricingVersion": "openai-standard-2026-11-16",
    "queryEmbeddingTokensEstimated": 14
  }
}
```

Token values above are illustrative. Generation usage is provider-reported and sums the draft and evidence-verification calls; query embedding tokens use a local cl100k_base estimate. Cost uses configurable input/output standard prices and is an estimate, excluding embedding/retries/cache discounts. A custom model returns null cost unless `Rag:PricedModel` and its prices are explicitly configured. No generation call means zero generation tokens/cost.

Abstention returns empty claims/citations and a message specific to the reason: `retrieval_disabled`, `no_context`, `insufficient_evidence` (model declines), `invalid_citations` (draft failed provenance validation), or `unsupported_claims` (a separate model evidence check returns false or malformed output). Every claimed citation must refer to the exact context supplied, still be organization-accessible, and quote source text verbatim. With prompt `markdown-rag-v4-evidence-check`, the model selects short `evidenceId` values; the server resolves them to original 6–1000-character excerpts, chunk IDs and provenance. The model's display omits U+200B/U+FEFF layout characters, while returned quotations retain the original characters. Existing indexed documents need no reindexing. Legacy quotation drafts still require exact matches. The verifier checks question/claim support against source text after citation validation; it is probabilistic and does not prove semantic entailment.

`400` validation problem example: `{ "errors": { "request": ["Question must contain 1–4000 characters."] } }`. Missing/rejected credentials or model configuration yields `503` with setup detail; other upstream failures yield `502`. Database errors yield `503` with migration/setup guidance. No provider error body or API key is exposed. Client cancellation propagates to downstream calls; already incurred provider charges are not reversed.

### Saved conversations, source passages and traces

- `GET /api/chat/conversations`: latest 50 `{ id, title, createdAt }` records in the current organization.
- `GET /api/chat/conversations/{id}`: latest 100 run snapshots in chronological order, or `404`.
- `GET /api/rag-runs/{id}`: one immutable snapshot, or `404`. Includes `request`, `question`, `response` (or null), `retrieval`, `generationMs`, `totalMs`, `providerResponseId`, and sanitized `error` (or null). New generated runs include `generation: { draft, validationFailure, evidenceCheck }`; citation failures contain `code` and optional zero-based `claimIndex`/`citationIndex`. `evidenceCheck`, when performed, contains `{ verdict, providerResponseId, supported }`. Older runs may have no generation diagnostics. The retrieval trace includes candidates with cosine ranks/scores, document/version/profile IDs and full text. Each `context` entry includes original `excerpts` with their evidence IDs; `contextText` is exactly the serialized source display sent to both draft and verification calls. Records include K limits, context/output budgets, tokenizer, embedding model/dimensions and prompt version.
- `GET /api/retrieval/chunks/{id}`: organization-authorized indexed text and provenance for any preserved version, including noncurrent versions; `404` if absent/removed. Never redirects to a newer chunk.
- `POST /api/retrieval/debug`: accepts the same request/filter shape, validates scope and returns retrieval/context only, without generation or persistence. May incur a query embedding request. Available only in Development (`404` otherwise). The context is what **would** be sent if generating an answer.

All routes explicitly use the development organization until M6 authentication. Saved run snapshots survive document deletion and can retain earlier evidence excerpts; original-file/chunk links become unavailable. No external web/file search or agent tools run in M2.

### Automatic query interpretation (2026-11-21)

A single unambiguous `filed on April 20, 2022` or `filed on 2022-04-20` phrase adds a filing-date filter. Explicit `FY2021` / `fiscal year 2021` phrases can fill an omitted fiscal-year filter; a bare year is not treated as a fiscal year. Company names and ticker aliases resolve against the organization's document-backed company catalog. Explicit `ticker` / `fiscalYear` fields take precedence and selected document IDs remain an additional constraint. Ambiguous multi-year/company questions do not infer a single filter; no matching scope does not trigger a broader fallback.

New traces have optional `queryAnalysis: { searchText, keywords, ticker, fiscalYear, filingDate, tickerSource, fiscalYearSource, warnings, version }`. Filter origins are `explicit`, `question`, or null. `searchText` is the exact text embedded for retrieval; generation still receives the original question. `keywords` lists focused tokens for inspection, not a keyword-retrieval branch. `version` is `query-analysis-v1`. `queryEmbeddingTokensEstimated` now counts the focused text actually embedded.

`score` remains cosine similarity and candidates remain in descending cosine order. `retrievalStrategy` is `vector_with_bm25_rerank`: context selection fuses original vector rank with query-term BM25 rank over candidate source text. The context array and serialized context show the actual model order; reranked context hits carry `selectionReason: query_bm25_rrf`. Candidate hits retain their original rank, score and metadata. Optional older `vector` / `vector_with_aggregate_rows` snapshots remain readable. No request schema change, migration or reindex is required.

### Filing comparisons and evidence verification (2026-11-22)

`queryAnalysis.version` is now `query-analysis-v2`, with optional `filingMonths` (month-start dates). Explicit “filed in April 2025” phrases constrain filing dates to that calendar month, independently of fiscal years. Multiple filing months are searched separately with `CandidateK` vector and keyword candidates per month, deduplicated and ranked before context assembly. `retrievalStrategy` is `hybrid_with_bm25_rerank` for this path; ordinary queries retain the vector path. Candidate count can therefore exceed `CandidateK`. Organization, document selection, current/ready version and embedding compatibility filters apply to both searches. Context selection interleaves the ranked documents for comparisons under the existing K/token limits. `searchText` can expand financial comparison vocabulary; `keywords` retain the question's figures for lexical matching.

Hits and serialized source records add nullable `filingDate`. The verifier receives server-resolved claims and numbered quotations, plus the exact assembled sources, rather than a JSON-encoded draft string. Its saved `evidenceCheck.verdict` now contains `{ reason, supported }`; rejection and malformed-output behavior remain fail-closed. The prompt explicitly permits supported arithmetic, table comparisons and dated transaction chronology. Model verification remains probabilistic.

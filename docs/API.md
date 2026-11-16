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

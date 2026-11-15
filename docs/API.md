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
`multipart/form-data`: `file` (required, `.md`/`.markdown`, UTF-8, at most `Ingestion:MaxUploadBytes`), `ticker` (required), `companyName` (required only for a ticker not yet known), `title`, `filingType` (`10-K`, `10-Q` or `OTHER`; default `OTHER`), `fiscalYear`, `periodEnd` (`yyyy-MM-dd`), `sourceUrl` (http/https).

- `202 Accepted` with `Location: /api/ingestion-jobs/{jobId}` and `{ "documentId", "versionId", "jobId" }`. Parsing and embedding run in the worker, not in the request.
- `200 OK` with the same ids plus `"duplicate": true` when identical bytes (SHA-256) were already uploaded in this organization.
- `400` validation problem: `{ "errors": { "file": ["Only Markdown files (.md, .markdown) are supported."] } }`.
- `413` when the file exceeds the size limit.

### `GET /api/documents`
Query: `ticker`, `status` (`pending|indexing|ready|failed`), `filingType`, `fiscalYear`, `page`, `pageSize` (max 100). Returns `{ items, page, pageSize, totalCount }`; each item has the current version, its chunk count and its latest job.

### `GET /api/documents/{id}` and `GET /api/documents/{id}/chunks?versionId=&page=&pageSize=`
Metadata with all versions and jobs; indexed chunks (`chunkId`, `chunkNumber`, `sectionPath`, `pageStart`/`pageEnd` (`null` for Markdown), `tokenCount`, `text`). Embeddings are never returned.

### `GET /api/documents/{id}/file?versionId=`
The original uploaded file, byte for byte (`X-Content-Type-Options: nosniff`, range requests supported).

### `GET /api/ingestion-jobs/{jobId}` and `POST /api/ingestion-jobs/{jobId}/retry`
Job `status` (`pending|running|completed|failed`), `stage` (`parsing|chunking|embedding|saving`), `attempts`, `lastError`. Retry re-queues a failed job (`202`); jobs in other states are returned unchanged.

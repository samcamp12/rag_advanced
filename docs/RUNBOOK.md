# Runbook

## 1. Database

1. Ensure the PostgreSQL service is running (`Get-Service *postgres*`).
2. Install **pgvector** into your PostgreSQL install. It is not bundled with the EDB Windows installer.
   - Windows: build from source per <https://github.com/pgvector/pgvector#windows> (requires Visual Studio C++ build tools, run as Administrator), or use a prebuilt binary matching your PostgreSQL major version. Afterwards `<PG>\share\extension\vector.control` must exist.
   - Linux/macOS: `apt install postgresql-<ver>-pgvector` / `brew install pgvector`.
3. Create the database:
   ```powershell
   & 'C:\Program Files\PostgreSQL\18\bin\psql.exe' -U postgres -h localhost -c "CREATE DATABASE financial_rag"
   ```
4. Put the connection string in `.env` (`ConnectionStrings__Postgres`).
5. Apply migrations: `.\scripts\migrate.ps1`. The initial migration runs `CREATE EXTENSION IF NOT EXISTS vector`, which needs a role allowed to create extensions (superuser, or database owner on PostgreSQL 13+ for trusted extensions — pgvector is trusted).

Check: `.\scripts\verify-db.ps1`, or the Settings page.

## 2. Reading readiness output

`GET /api/health/ready` returns per-check details:

| Check | Failing means |
| --- | --- |
| database | wrong host/credentials or server stopped (only the exception type is reported; see API logs) |
| pgvector | extension not installed on the server, or migrations not applied |
| migrations | run `.\scripts\migrate.ps1` |
| openai | informational on the health page; required for indexing (jobs fail with a clear message without it) |

## 3. Adding a migration

```powershell
cd backend
dotnet tool restore
dotnet ef migrations add <Name> --project FinancialRag.Infrastructure --startup-project FinancialRag.Api --output-dir Persistence/Migrations
```

## 4. Secrets

API keys and passwords live only in `.env` (gitignored) or environment variables on the server. Never put them in `appsettings*.json` or the frontend.

## 5. Markdown ingestion

1. Set `OpenAI__ApiKey` in `.env`, run `.\scripts\migrate.ps1`, then `.\scripts\dev.ps1` (starts API, **worker** and UI). The worker must be running or jobs stay `pending`.
2. Upload on the Documents page or with `curl` (see README). Watch `GET /api/ingestion-jobs/{jobId}`.
3. Troubleshooting:

| Symptom | Cause / fix |
| --- | --- |
| Job stays `pending` | Worker not running, or database unreachable (see worker logs). |
| Job `failed`: "OpenAI API key is not configured" / "key was rejected" | Fix `OpenAI__ApiKey`, restart the worker, click **Retry**. |
| Job `failed`: dimension mismatch | `OpenAI__EmbeddingModel` does not return 1536 dimensions for `OpenAI__EmbeddingDimensions`. |
| Job `failed`: "no indexable text" | The file only contained whitespace/front matter. |
| `HTTP 429` in logs | Rate limit; the client backs off up to 5 times, then the job is retried (max 3 attempts). |

Original files live under `Storage__RootPath` (default `%LOCALAPPDATA%\FinancialRag\storage`); the API and worker must share it.

## 6. M2 Markdown RAG

Apply migrations and restart the application. `scripts/migrate.ps1 -Configuration Release` avoids output locks held by a running Debug API/worker. Keep `OpenAI__ApiKey` server-side. Empty `OpenAI__GenerationModel` uses `gpt-5.4-mini-2026-03-17`; choose another Responses/structured-output-compatible model if your API project lacks access. Restart the API after changing environment settings. The embedding model must still match the stored index profile; a generation-model change alone needs no reindexing.

Ask a self-contained question in Chat; choose indexed documents or explicit company/fiscal-year filters. Citation buttons show exact text plus a version-specific download. No page number is claimed for Markdown. Open the retrieval trace to check whether the relevant passage was among the final context, not just among candidates. Turning retrieval off intentionally abstains; it is an evidence-dependence check.

If a response is 503 mentioning credentials/model, check server configuration and account access. A 503 mentioning migration/database requires the migration or database repair. A 502 indicates upstream generation/embedding failure; retry or inspect the sanitized saved run. Invalid citations produce abstention rather than an HTTP failure; inspect its trace and evidence. Empty retrieval can mean no ready current versions, restrictive filters, or an incompatible embedding model/profile.

For `invalid_citations`, open the saved trace to see the model draft and exact validation code (for example `unknown_evidence_id` or `unauthorized_chunk`). The `markdown-rag-v2-excerpt-ids` prompt selects server-held excerpts instead of asking the model to reproduce table formatting and invisible Unicode. Restart the API after this code update; no migration or reindexing is needed. Existing saved failures are immutable and retain their old prompt version; submit a new question to verify the update. The prompt also requires explicit column-year labels before interpreting comparative financial tables.

Replacement is for corrections to the same filing; it preserves original metadata and rejects detected company/period conflicts. Do not use it for the next quarter's filing. Pending/indexing/review documents cannot be replaced. The newly uploaded version becomes current immediately; failed indexing requires Retry before it can answer. Original historical downloads remain available by `versionId`. Removing the logical document deletes all versions; conversation/trace snapshots remain, with unavailable live sources clearly indicated.

Verification commands: `scripts/ci.ps1` for offline checks; `scripts/verify-m2.ps1` for isolated PostgreSQL schemas with fake providers; `scripts/verify-m2.ps1 -OpenAI` for a small billed acceptance test using configured credentials. These M2 tests isolate their schema/history/storage and never process the running application's queue. See `docs/M2_DEMO.md`.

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

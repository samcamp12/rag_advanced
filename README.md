# Financial Research Copilot

Source-grounded research over public-company filings (initial focus: CRCL, NBIS, IREN, BE). Upload filing PDFs, index them locally, and ask questions answered with page-level citations. See [FINANCIAL_RAG_CODING_PLAN.md](FINANCIAL_RAG_CODING_PLAN.md) for the full roadmap.

**Current status: M0 (bootstrap) + Markdown upload and indexing.** You can upload `.md` files with filing metadata; a background worker parses them, splits them into 600-token chunks (100 overlap), embeds the chunks with OpenAI and stores text, vectors and a full-text column in PostgreSQL. PDF upload, retrieval and chat are not built yet (those pages are labeled "Not implemented yet").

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
Copy-Item .env.example .env        # then edit the connection string
# create the database and install pgvector: docs/RUNBOOK.md
.\scripts\migrate.ps1              # creates the 'vector' extension and tables
.\scripts\dev.ps1                  # API :5110, ingestion worker, UI :5173
```

Open http://localhost:5173/settings to see readiness (database, pgvector, migrations, OpenAI key). Health and tests need no API key. **Indexing needs `OpenAI__ApiKey`** in `.env`; without it an upload is accepted, but its job fails with a clear message and can be retried from the Documents page once the key is set.

## Upload a Markdown file

Documents page → choose a `.md`/`.markdown` file, enter a ticker (CRCL, NBIS, IREN, BE are seeded; another ticker also needs a company name), optional filing type/year/period/source URL → **Upload and index**. The status goes pending → indexing → ready. The same file (SHA-256) uploaded twice is not duplicated. Limits: UTF-8 text, 10 MB by default (`Ingestion__MaxUploadBytes`).

Or via API:

```powershell
curl.exe -F "file=@notes.md" -F "ticker=CRCL" -F "filingType=10-Q" -F "fiscalYear=2025" http://localhost:5110/api/documents
```

## Verify

```powershell
.\scripts\ci.ps1         # offline: backend build+tests, frontend lint+tests+build (no DB/API key)
.\scripts\verify-db.ps1  # live: migrated DB, seeded companies, pgvector distance query
curl http://localhost:5110/api/health        # liveness -> 200
curl http://localhost:5110/api/health/ready  # 200 when DB + pgvector + migrations OK, else 503 with details
```

## Layout

```
backend/   FinancialRag.{Api,Application,Domain,Infrastructure,Worker,Tests}
frontend/  React 19 + TypeScript + Vite
docs/      ARCHITECTURE.md, RUNBOOK.md, API.md, DECISIONS.md
scripts/   dev, migrate, ci, verify-db
```

## Known limitations

- Live database verification requires PostgreSQL credentials and pgvector on your machine. The offline suite covers parsing, chunking, validation, the OpenAI client (fake HTTP) and the HTTP layer; the database-backed upload/index flow is covered only by opt-in live tests (`verify-db.ps1`), which have **not been run yet** because pgvector was not installed on the development machine. The job-claim SQL and generated `tsvector` column were checked on a throwaway PostgreSQL 18 without pgvector.
- Only Markdown is ingested; there is no PDF viewer, retrieval or chat yet.
- A failed job is retried automatically up to 3 attempts for transient errors; configuration errors (missing key, wrong dimensions) fail at once and need a manual **Retry**.
- No authentication; a single seeded development organization is used (M6 adds auth and tenancy).

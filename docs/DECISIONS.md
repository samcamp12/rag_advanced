# Decisions

| # | Decision | Reason |
| --- | --- | --- |
| 1 | Built-in ASP.NET OpenAPI (`AddOpenApi`) instead of Swashbuckle | Fewer dependencies; Swashbuckle had no clear gain for M0. `Microsoft.OpenApi` pinned to 2.13.0 because the 2.0.0 transitive version has a high-severity advisory (NU1903). |
| 2 | `.slnx` solution format | Default for the .NET 10 SDK. |
| 3 | EF Core migrations with `HasPostgresExtension("vector")` | Extension creation is versioned with the schema. |
| 4 | Health split into liveness and readiness | Health works without DB/credentials; readiness reports exactly what is missing. |
| 5 | Seed `Development Organization` and the four target companies via migration | Single dev organization until M6 tenancy; tickers come from readme.txt. |
| 6 | Node 20.19+/22 required | Vite 8 / Vitest 5 do not support Node 18. |
| 7 | Live DB test is opt-in (`RUN_LIVE_TESTS=1`) | Default tests run without PostgreSQL or an API key. |
| 8 | Markdown ingestion first (before PDF/Docling) | Lets the full upload -> job -> chunk -> embed -> store path be built and tested without Python. Markdown pages are unknown (`NULL`), never fabricated. |
| 9 | Parser/chunker are pure functions behind `IDocumentParser` / `ITextTokenizer` | Offline tests with a fake word tokenizer; production uses cl100k_base (`Microsoft.ML.Tokenizers`), the tokenizer of `text-embedding-3-*`. Chunk text is a slice of the original text (offsets), never re-decoded. |
| 10 | OpenAI embeddings via REST `HttpClient` with explicit retry/backoff | Avoids depending on SDK method names; honors `Retry-After`; auth error details are never surfaced, to avoid echoing key fragments. |
| 11 | Jobs are claimed with a single `UPDATE ... WHERE id = (SELECT ... FOR UPDATE SKIP LOCKED) RETURNING id` and a lease | Multiple workers are safe; jobs whose worker died are re-claimed after the lease; exhausted jobs are failed visibly. |
| 12 | Chunks, vectors and the `ready` status are written in one transaction | A failed job never leaves a half-built index. |
| 13 | `OpenAI:EmbeddingDimensions` must be 1536 | The column is `vector(1536)`; another size needs a new column and index profile. |
| 14 | `document_versions.organization_id` is denormalized | Lets a unique index enforce SHA-256 dedupe per organization, race-free. |
| 15 | Upload endpoint calls `DisableAntiforgery()` | No cookie auth exists yet; revisit in M6. |

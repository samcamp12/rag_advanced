# Decisions

## Filing-comparison fixes (2026-11-22)

- Keep normal vector retrieval; use the existing full-text index to supplement candidates for explicitly requested filing months. Search those months separately and interleave their documents during context selection so one report cannot crowd out the other. Reuse the current BM25/RRF reranker, with financial comparison vocabulary and separate lexical terms retaining requested numbers. No new dependency, migration, agent loop or reindexing.
- Supply explicit source filing dates and server-resolved numbered citations to evidence verification. Permit direct arithmetic and chronology, record a short reason before the Boolean verdict, and keep unsupported/malformed checks withholding the entire answer. A model verdict is still an estimate, not a correctness guarantee.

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

## M2 decisions (2026-11-16)

- Use the pinned `gpt-5.4-mini-2026-03-17` generation snapshot for a balance of cost and structured-answer capability. The earlier GPT-4.1 mini example is not the chosen default: its current documentation marks it deprecated. The default is overridable without changing embeddings. Official reference: https://developers.openai.com/api/docs/models/gpt-5.4-mini.
- Use Responses REST with strict JSON Schema, `store=false`, and an empty tool list. Grounding output is claims plus verbatim quotes, not provider-generated URLs. Reference: https://developers.openai.com/api/docs/guides/structured-outputs.
- M2 keeps exact cosine vector candidate search; no raw keyword/vector score blending or approximate index. Query-aware context reranking was added below. Enforce organization, selected documents, ticker/year, current/ready status and compatible embedding model/dimensions in SQL before ranking and limiting. Reference: https://github.com/pgvector/pgvector-dotnet.
- Keep whole chunks under a cl100k_base context budget including serialized source metadata; trace exactly those strings. Reject the entire answer if a citation is invalid. Structural provenance validation and semantic grounding are different guarantees; M3 must measure support/accuracy.
- Preserve immutable original files/chunks per replacement version, keep logical filing metadata stable, and make the new version current immediately. Abstain while it indexes instead of answering from stale data. The user explicitly selected version preservation.
- Persist each conversation turn and retrieval hit/context as an immutable JSON snapshot under `rag_runs`; separate messages/hits tables are unnecessary for M2 replay. Snapshot retention survives document deletion and is documented. Access to live sources and every trace is explicitly organization scoped.
- Keep public contracts additive: document upload/deduplication still behaves as before; replacement is an explicit new endpoint. No PDF ingestion or fabricated page links are introduced.

### Query-aware context selection (2026-11-21)

The retained-businesses failure had the direct answer at vector rank 9 but selected only ranks 1–5. Apply BM25 and reciprocal-rank fusion within the existing scoped candidate pool before assembling context. This is query-dependent and uses source text, with no company, answer, or financial-metric promotion rules. Original candidate ranks and cosine scores stay unchanged; context order and the strategy label distinguish selection. Whole-chunk budgeting and exact excerpt authorization remain enforced. The grounding prompt also preserves retained/divested relationships and requires abstention when an unresolved reference lacks the actual names. Citation validation still checks provenance, not semantic entailment.

Live verification showed that stronger instructions alone could still produce an invented retained-business list from the incomplete original context. Source-valid drafts therefore receive a separate model evidence check using the question, draft and complete context. Only an explicit supported verdict permits returning the original draft. Rejection or a malformed verdict withholds all claims and citations. The extra call's usage and latency are included in totals, and diagnostics retain its verdict and response ID. This is a probabilistic guard, not proof; systematic evaluation remains necessary.

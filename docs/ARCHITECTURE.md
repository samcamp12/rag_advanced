# Architecture (M0)

```
React (Vite, :5173) --/api proxy--> FinancialRag.Api (:5110) --> PostgreSQL + pgvector
                                         |
                       Application (options, readiness rules)  <- Domain (entities, abstractions)
                                         |
                       Infrastructure (EF Core/Npgsql, diagnostics)
FinancialRag.Worker: idle host (ingestion queue arrives in M1)
```

- **Domain**: entities (`Organization`, `Company`) and the provider abstractions `IDocumentParser`, `IEmbeddingProvider`, `IRetriever`, `IChatModel`, `IRagEvaluator`, `IAgentTool`. Retrieval and tool contexts carry an organization id so authorization is enforced by the backend, not the model.
- **Application**: validated options (`DatabaseOptions`, `OpenAiOptions`, `CorsOptions`) and the pure `ReadinessEvaluator`.
- **Infrastructure**: `AppDbContext` (snake_case tables, `vector` extension, seeded development organization and CRCL/NBIS/IREN/BE), `DatabaseDiagnostics`.
- **Configuration validation** runs at startup (`ValidateOnStart`): a missing connection string fails fast with a clear message; the OpenAI key is optional until M1.

Schema grows per milestone; M0 only holds `organizations` and `companies`.

## Markdown ingestion

```
POST /api/documents -> validate (extension, UTF-8, size, metadata) -> SHA-256 dedupe
   -> original saved untouched under Storage:RootPath -> rows: document, version(pending), job(pending) -> 202
Worker: claim job (lease) -> parse (MarkdownDocumentParser) -> chunk (FixedTokenChunker 600/100, cl100k_base)
   -> embed in batches of 64 (OpenAI, retry/backoff) -> one transaction: chunks + version ready + job completed
```

Tables added: `documents`, `document_versions`, `ingestion_jobs`, `index_profiles`, `document_chunks` (`embedding vector(1536)`, generated `search_vector tsvector` with GIN index). Every chunk references the immutable `index_profile` (parser version, strategy, size, overlap, embedding model/dimensions) it was built with. Retrieval is not implemented yet.

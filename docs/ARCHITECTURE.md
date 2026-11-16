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
POST /api/documents -> validate (extension, UTF-8, size, metadata) -> SHA-256 and accession-number dedupe
   -> resolve metadata (user input + EDGAR file name + cover page + known companies)
   -> original saved untouched under Storage:RootPath
   -> no blocking issue: document, version(pending), job(pending) -> 202
   -> blocking issue:    document, version(needs_review), NO job -> 202 {needsReview, issues}
POST /api/documents/{id}/confirm-metadata -> user decision applied -> version(pending) + job(pending)
Worker: claim job (lease) -> parse (MarkdownDocumentParser) -> chunk (FixedTokenChunker 600/100, cl100k_base)
   -> prepend a context header to every chunk -> embed in batches of 64 (OpenAI, retry/backoff)
   -> one transaction: chunks + version ready + job completed
```

Tables added: `documents`, `document_versions`, `ingestion_jobs`, `index_profiles`, `document_chunks` (`embedding vector(1536)`, generated `search_vector tsvector` with GIN index). Every chunk references the immutable `index_profile` (parser version, strategy, size, overlap, embedding model/dimensions) it was built with. Retrieval is not implemented yet.

### Time and company metadata

- **Two dates.** `filing_date` is when the filing became public (from the file name); `period_end` is what the numbers describe (from the cover page: "For the fiscal year/quarterly period ended ..."). `fiscal_year` is named after the calendar year in which the fiscal year ends; `fiscal_quarter` is 1-4 for 10-Q. The fiscal year end comes from, in order: the annual report's own period end, the company record (learned from its 10-K/20-F), "year ended Month Day" text in the filing, and finally a calendar-year assumption flagged with a warning. 6-Ks have no cover period, so they are dated by filing date; a period is only taken from "three months ended ..." text in the body.
- **Companies are stable; tickers and names are aliases.** `company_identifiers` stores former/alternate tickers and names (seeded: Nebius Group = YNDX / "Yandex N.V."). `documents` keeps `ticker_as_filed` and `company_name_as_filed` exactly as printed, so an old filing under a former ticker still resolves to the current company.
- **Conflict rules** (`MetadataResolver`, pure and unit-tested): a cover ticker that is a registered alias of the entered ticker's company is accepted silently; an unregistered one is accepted with a warning only when the document's company name matches, and the alias is recorded; anything else blocks (`needs_review`). Form type, filing date or period end that contradict the file name or cover page also block, as does a filing date before its period end. Every value keeps its source (`form`, `filename`, `cover-page`, `body-text`, `name-match`, `company-record`, `assumed-calendar`, `user-confirmed`) in `documents.metadata_sources`.
- **Chunk context header.** Each chunk is embedded and keyword-indexed as `Company (TICKER; filed as OLD NAME, OLDTICKER) | 10-Q | Quarter ended 2026-09-30 (Q1 FY2027) | Filed 2026-11-05 | Section: ...` followed by the text, so quarters of one company are distinguishable. The header is stored in `document_chunks.context_header`, not in `text`, and its version is part of the chunk strategy of the index profile (`fixed_tokens+ctx1`); chunks indexed before this change belong to the older profile and are not rewritten.
- Not built yet: time filters and query-time period parsing in the retriever (the filing/period columns and indexes are ready), 10-K/A and other amendments.

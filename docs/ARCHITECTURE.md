# Architecture (M2, Markdown corpus)

```
React (Vite, :5173) --/api proxy--> FinancialRag.Api (:5110) --> PostgreSQL + pgvector
                                         |
                       Application (options, readiness rules)  <- Domain (entities, abstractions)
                                         |
                       Infrastructure (EF Core/Npgsql, diagnostics)
FinancialRag.Worker: durable ingestion queue, parsing/chunking/embedding
```

- **Domain**: organization, company, document, version, index, conversation and run entities; provider abstractions `IDocumentParser`, `IEmbeddingProvider`, `IRetriever`, `IChatModel`, `IRagEvaluator`, `IAgentTool`. Retrieval and tool contexts carry an organization id so authorization is enforced by the backend, not the model.
- **Application**: validated options (`DatabaseOptions`, `OpenAiOptions`, `CorsOptions`) and the pure `ReadinessEvaluator`.
- **Infrastructure**: `AppDbContext` (snake_case tables, `vector` extension, seeded development organization and CRCL/NBIS/IREN/BE), `DatabaseDiagnostics`.
- **Configuration validation** runs at startup (`ValidateOnStart`): a missing connection string fails fast with a clear message; the OpenAI key is optional until M1.

Schema grows per milestone; M2 adds `conversations` and `rag_runs` with immutable JSON turn snapshots. User/assistant messages, citations and retrieval hits are embedded in these snapshots rather than separate tables at this stage.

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

Tables added: `documents`, `document_versions`, `ingestion_jobs`, `index_profiles`, `document_chunks` (`embedding vector(1536)`, generated `search_vector tsvector` with GIN index). Every chunk references the immutable `index_profile` (parser version, strategy, size, overlap, embedding model/dimensions) it was built with.

### Time and company metadata

- **Two dates.** `filing_date` is when the filing became public (from the file name); `period_end` is what the numbers describe (from the cover page: "For the fiscal year/quarterly period ended ..."). `fiscal_year` is named after the calendar year in which the fiscal year ends; `fiscal_quarter` is 1-4 for 10-Q. The fiscal year end comes from, in order: the annual report's own period end, the company record (learned from its 10-K/20-F), "year ended Month Day" text in the filing, and finally a calendar-year assumption flagged with a warning. 6-Ks have no cover period, so they are dated by filing date; a period is only taken from "three months ended ..." text in the body.
- **Companies are stable; tickers and names are aliases.** `company_identifiers` stores former/alternate tickers and names (seeded: Nebius Group = YNDX / "Yandex N.V."). `documents` keeps `ticker_as_filed` and `company_name_as_filed` exactly as printed, so an old filing under a former ticker still resolves to the current company.
- **Conflict rules** (`MetadataResolver`, pure and unit-tested): a cover ticker that is a registered alias of the entered ticker's company is accepted silently; an unregistered one is accepted with a warning only when the document's company name matches, and the alias is recorded; anything else blocks (`needs_review`). Form type, filing date or period end that contradict the file name or cover page also block, as does a filing date before its period end. Every value keeps its source (`form`, `filename`, `cover-page`, `body-text`, `name-match`, `company-record`, `assumed-calendar`, `user-confirmed`) in `documents.metadata_sources`.
- **Chunk context header.** Each chunk is embedded and keyword-indexed as `Company (TICKER; filed as OLD NAME, OLDTICKER) | 10-Q | Quarter ended 2026-09-30 (Q1 FY2027) | Filed 2026-11-05 | Section: ...` followed by the text, so quarters of one company are distinguishable. The header is stored in `document_chunks.context_header`, not in `text`, and its version is part of the chunk strategy of the index profile (`fixed_tokens+ctx1`); chunks indexed before this change belong to the older profile and are not rewritten.
- M2 supports explicit ticker, fiscal-year and document-ID filters plus limited extraction of explicitly named fiscal years and filing dates. Relative periods, arbitrary date ranges and amended filing ingestion remain deferred.

## Baseline RAG

`RagService` in Application orchestrates scoped vector retrieval, `Grounding.Assemble`, `IChatModel`, citation validation, and `IRagStore`. Infrastructure supplies `VectorRetriever` (pgvector cosine distance through EF), `OpenAiChatModel` (Responses REST API), and `RagStore` (PostgreSQL). No new packages or provider SDK assumptions are required.

Only current, ready versions from the explicit organization and selected documents are searched. Index profile model and dimensions must match the configured query embedding model; incompatible chunks are excluded. Candidate K defaults to 20 and final K to 5. Whole chunks plus serialized metadata must fit the 5,000-token context budget, measured exactly with the existing cl100k_base tokenizer, including Unicode token counts. This is the reproducible budget tokenizer; actual generation input/output usage comes from OpenAI and can differ because of its tokenizer, instructions and question. Similarity is `1 - cosine_distance`, not a calibrated confidence. No threshold is enabled.

Query preprocessing (`query-analysis-v1`) extracts a single explicit `FY2021` / `fiscal year 2021`, an unambiguous `filed on Month D, YYYY` / ISO date, and an unambiguous company identity from the organization's document-backed company/alias catalog. Canonical tickers drive the existing SQL filter; aliases such as Yandex/YNDX resolve to NBIS through stored metadata, not a hardcoded company list. Explicit chat filters take precedence, with conflicts recorded in the trace. Multiple years/companies are not narrowed to the first one, an unqualified year is not assumed to be a fiscal year, and a short ticker such as BE does not match an ordinary lower-case word.

Filing boilerplate and company/year phrases already represented by effective filters are removed from the retrieval text. General question filler is dropped while metric qualifiers, negation, and unresolved scope are retained. `SearchText` is embedded by the unchanged vector retriever; `Keywords` is a diagnostic token list, not a full-text-search query. Generation still receives the original question. Traces persist focused search text, effective filters, filter origins, warnings and preprocessing version. Query-embedding token estimates count the actual focused text.

The earlier `vector_with_aggregate_rows` revenue-specific heuristic has been removed from execution. New runs use ordinary cosine ordering and `RetrievalStrategy = vector`; historical snapshots remain readable and can still display the earlier label. There is no metric-specific row promotion, hybrid/RRF search or new ingestion profile. Fixed chunking and table-header splits remain limitations.

Prompt `markdown-rag-v3-question-scope` explicitly rejects substituting segment revenue, segment shares or pre-elimination totals for consolidated revenue. Missing requested evidence must cause abstention. This instruction improves behavior but is not a deterministic semantic guarantee. The UI calls citations **source-checked** and explains that source access/exact-quote checks do not establish answer correctness.

The model sees the question and JSON source records. It returns strict-schema claims with chunk IDs and exact quoted excerpts. Every claim must have citations; the server accepts the entire answer only if every citation belongs to the supplied context, still exists in the organization, and quotes a contiguous substring of the indexed text. It derives version/page/title metadata and citation numbers itself. Invalid citations or insufficient evidence produce a fixed abstention, never a partly accepted answer. Empty or disabled retrieval skips generation. Sources are untrusted data, not instructions; quote validation alone cannot prove semantic entailment.

The pinned default generation model is `gpt-5.4-mini-2026-03-17`, with the provider's default reasoning setting and an 1,800-output-token limit. No hosted tools are registered; `tools=[]` and `store=false` are explicit. Retries are bounded for 429/5xx; provider error bodies are not exposed. Configuration/authentication failures become actionable 503 problem details; other upstream failures return 502. Model IDs and actual usage are saved per run. Cost is an estimate based on versioned configurable standard prices, excluding embedding, cached-input discounts and retry charges; custom models have no estimate unless pricing is explicitly configured to match.

Conversation history groups independently searched turns. Previous answers are not supplied as evidence. Each run records filters, compatible embedding model/dimensions, candidate ranks/scores and profile IDs, exact assembled context, prompt version, K/budget/output settings, generation model, token usage, provider response ID, timings, answer/citations or a sanitized provider error. Missing sources remain visible as historical snapshots; current source access always checks the organization again. Conversations list the latest 50 and a conversation loads its latest 100 runs.

## Version replacement

`POST /api/documents/{id}/versions` validates a Markdown correction against the existing filing's company/period metadata. Different filings must be uploaded separately. It locks the logical document, rejects active ingestion/review and duplicates, writes a distinct original file and creates a new ingestion job/version. The old version is retained; a partial unique index enforces at most one current version. The old flag is cleared and the new version inserted in one database transaction. A failed insert cleans up the new file. While the current replacement is pending/indexing/failed, new retrieval deliberately does not fall back to stale amounts. Historical citations and downloads resolve by explicit version ID.

Deletion of a document removes its versions/chunks/jobs/files through the existing workflow. Conversation snapshots have no cascading chunk foreign keys and remain an audit record; their unavailable-source links fail clearly instead of being redirected to newer evidence. Authentication and document-specific permission rules remain M6; current APIs use the explicitly seeded development organization. The standalone retrieval debug endpoint is Development-only.

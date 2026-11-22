# M2: Markdown baseline RAG demo

## Run the demonstration

1. Configure `.env` from `.env.example` with the local PostgreSQL connection and server-side OpenAI key. The chosen generation default is `gpt-5.4-mini-2026-03-17`. It must be accessible to the configured API project. Keep the existing `text-embedding-3-small`/1536 embedding profile.
2. Apply migrations (`scripts/migrate.ps1`; use `-Configuration Release` if a running Debug server locks its build files), restart the app with `scripts/dev.ps1`, and check Settings.
3. Upload `samples/synthetic/Aurora_Project_2027_v1.md` with ticker `CRCL`, title `Fictional Aurora budget`, filing type `OTHER`, fiscal year `2027`. The file is explicitly fictional. Wait for ready.
4. In Chat, select only that document and ask: **What is the approved budget for Project Aurora-ZX71? Include the amount and unit.** Expect $47.83 million with a validated quote. Click its citation: version 1, a real chunk/heading and a version-specific original download; Markdown page remains unknown.
5. Inspect the linked retrieval trace. Verify the quoted chunk appears in the exact context, not just the candidate list. Observe real provider token usage and measured timings; costs are labeled estimates.
6. In the Library open **Replace file / versions**, select `Aurora_Project_2027_v2.md`, and choose **Replace and index**. Both original versions remain in the version list. While v2 indexes, new retrieval abstains instead of using the old current amount.
7. After v2 becomes ready, repeat the question. Expect $62.15 million and a different version/chunk citation. Open the older saved answer: its citation still points to v1's $47.83 million text/download.
8. Uncheck **Use indexed evidence** and repeat. Expect abstention, zero generation tokens and no citations. Re-enable it and ask for the fictional director's undisclosed telephone number: expect abstention rather than an invented answer.
9. Removing the logical document deletes both versions. Historical conversation/trace snapshots remain, but opening the live source reports it unavailable.

## Verification and scope

Verified on 2026-11-16:

- Offline backend suite: 133 passed (9 live tests skipped in the offline run). Covers context budgets, source/version resolution, fake/wrong quotes, malformed/refused answers, scope checks, SQL translation, Responses wire contracts, sanitized setup errors, retry limits and endpoint validation.
- Frontend: 27 tests passed, including selection/filter payloads, evidence and historical download links, missing-source/setup errors, disabled retrieval, trace rendering and replacement upload/history. Production build and lint passed.
- Isolated PostgreSQL integration: passed. Uses a unique temporary schema with an explicitly schema-qualified migration history and temporary original storage; does not see or process application queue rows. Verified replacement/deduplication, current/ready filters, ticker/year/org scope, mismatched embedding model exclusion, persisted conversations and old-version source/download access.
- Real OpenAI acceptance: passed with the configured credentials and the selected default model. Indexed fictional amounts with the real embedding provider, generated answers for v1 and v2, validated quotes, verified retrieval-disabled abstention, and abstained on an unsupported question. This is a small acceptance test, not an accuracy benchmark.

Repeat with `scripts/verify-m2.ps1` (live PostgreSQL, fake providers), or `scripts/verify-m2.ps1 -OpenAI` (also a small billed API test). Offline tests remain credential-free. The older `IngestionLiveTests`/database tests are separate and were not run as part of this isolated M2 check.

M2 intentionally uses Markdown sections/chunks, exact vector search and independent question turns. PDF/Docling/page viewing is deferred. M3 is next: versioned golden questions, systematic quality/abstention/citation metrics, and Experiment Lab. Semantic grounding still depends on the model; structural quote validation is not a formal proof that a generated claim is true.

## Consolidated revenue regression (2026-11-21)

Question: “According to the annual report filed on April 20, 2022, what were Yandex’s total consolidated revenues for fiscal year 2021?”

The saved failing run answered with the Yandex Market segment's RUB 35,288 million and 9.9% share. All five supplied context chunks were segment/cost narratives; none contained the requested consolidated total. Search was unfiltered across filings, so other annual reports competed for context. With the original query restricted to the requested document, the segment-revenue table containing RUB 356,171 million ranked 17th and remained outside the final five. Citation validation accepted real source text but did not establish that the answer addressed the requested metric.

The fiscal-year-filtered run was also inspected: it answered RUB 356,172 million, but none of its five context passages contained the actual consolidated total. A near-matching answer did not establish successful evidence retrieval.

The final fix replaces the initial revenue-row heuristic with general query preprocessing: company/alias, explicit fiscal year and filing date extraction, plus focused search text. Existing explicit chat filters take precedence. A question about Yandex's FY2021 consolidated revenues in the April 20, 2022 filing becomes company NBIS, fiscal year 2021, filing date 2022-04-20, and search text “total consolidated revenues.” Ordinary cosine search retrieves the complete consolidated-revenue table at rank 2. The original question still goes to generation. There is no financial-metric pattern, table-row promotion or extra model call. Citation UI wording remains “source-checked,” with its limits explained.

Verified against the existing corpus using a separate fixed API process and the real model:

- Original question: RUB 356,171 million, citing the total-revenue row in the April 20, 2022 filing.
- Neighboring question for the April 20, 2023 filing / FY2022: RUB 521,699 million, citing that filing.
- Different metric: FY2021 consolidated net loss was RUB 14,653 million ($197.2 million), matching the filing's consolidated statement. An unsupported FY2026 question scoped to the April 2025 filing abstained with no context. A FY2021/FY2022 comparison did not infer a single fiscal-year filter.
- Real-model regression: segment-only evidence abstains; supplying the consolidated table produces the correct total. The fixture labels the requested company and filing date accurately.
- Isolated PostgreSQL regression: inferred company/year/date filters exclude a different-year filing and keep ordinary cosine ordering; wrong organization, document, ticker, fiscal year, filing date, failed/noncurrent versions and incompatible embedding models remain excluded. Company lookup stays organization scoped. Existing version-replacement and fictional changed-amount real-model checks also passed (4 M2 live tests total).
- Offline backend: 161 passed, 11 opt-in tests skipped. Frontend: 30 passed; lint and production build passed. Release backend build passed with warnings treated as errors. Query-analysis tests cover aliases, unknown/multiple companies, multiple years, explicit-filter precedence, negation/metric qualifiers, focused embedding usage, and preservation of the original generation question.

Repeat the isolated/live regressions with `scripts/verify-m2.ps1` or `scripts/verify-m2.ps1 -OpenAI` (billed model checks). Restart the API to load the fix; no migration, upload or reindex is needed. Historical answer snapshots remain unchanged. These filing answers and small fixture tests are regression checks, not an accuracy benchmark. Extraction is intentionally conservative and does not understand arbitrary relative periods or date ranges; evaluate more cases before extending it.

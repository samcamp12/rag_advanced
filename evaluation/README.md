# Reddit crosscheck

## NBIS regression and prompt comparison

`nbis-crosscheck.json` preserves the previous 14 NBIS questions and their expected answers, including three unanswerable questions. Run them against the current API with `.\scripts\test-nbis.ps1` from the repository root. This writes a new `evaluation/results/nbis-current-<UTC timestamp>/` folder, complete traces, and an HTML answer-key comparison. Normal model charges apply. Output distinguishes actual insufficient-evidence abstention from technical rejection; `answered` is an API outcome, not an automatic correctness grade.

The opt-in C# `PromptComparisonLiveTests` replays a compact candidate prompt pair on exactly those saved contexts, using the same model and output limit. Set `NBIS_EVALUATION_PATH` to the printed baseline folder, load `.env` with `scripts/load-env.ps1`, set `RUN_PROMPT_COMPARISON=1`, and run `dotnet test backend/FinancialRag.Tests --configuration Release --filter FullyQualifiedName~PromptComparisonLiveTests`. Clear the flag afterward. It writes `prompt-variants.json` (exact instruction-token counts) and `compact-results.json` (drafts, verification verdicts, claims and citations). The test passing means the experiment completed all 14 cases; semantic correctness must be reviewed against the frozen key.

The first paired evaluation matched all 14 NBIS answers for both current and compact prompts (11 factual, 3 insufficient-evidence abstentions). Instruction tokens fell from 1,208 to 384. Both added extra details to Q10; the compact answer was more verbose. This is one sample per existing regression question, not held-out or repeat-sampled validation. The prompt pair changes together, so the experiment does not isolate generation from verification changes. No production prompt was changed. Compare both NBIS and Reddit, plus new held-out questions, before promoting a compact candidate.

`reddit-crosscheck.json` contains the 24 questions and expected answers from the chat: 11 direct facts, 4 paraphrases, 4 cross-period checks, and 5 questions the supplied documents cannot answer. Each entry includes source filenames/line references and grading rules. Financial magnitudes use dollars internally; the expected-answer prose uses millions.

## Run all questions

The project also provides a PowerShell runner, so Python is optional:

```powershell
.\scripts\test-reddit.ps1
.\scripts\test-reddit.ps1 -QuestionIds Q06,Q12,Q17,Q18
.\scripts\test-reddit.ps1 -List
```

This runs questions sequentially and writes HTML/JSON/CSV reports under `evaluation/results/reddit-ps-<UTC timestamp>/`. It uses the same answer key and screening rules described below. The C# retrieval regression tests run with `dotnet test backend/FinancialRag.Tests --filter FullyQualifiedName~QueryRerankerTests`.

`DerivedEvidenceLiveTests` is an additional opt-in C# model test: it checks a correct synthetic quarter calculation, wrong arithmetic, and an uncited input. It uses the existing `RUN_OPENAI_TESTS=1` / `OpenAI__ApiKey` convention and makes three billed verification calls without accessing the database or user documents. Normal test runs skip it.

From the repository root, with Python 3.10+ (no pip packages needed):

```powershell
# Terminal 1: start the app, unless it is already running.
.\scripts\dev.ps1

# Terminal 2: only if the Reddit files have not already been imported.
.\scripts\import-folder.ps1 -Path 'C:\Users\jiwan\Downloads\documents\Reddit'
# Wait until all 11 filings show Ready on the Documents page.

# Run all 24 questions through the same API used by Chat.
python .\evaluation\run_crosscheck.py
```

The runner checks that all 11 exact filenames have ready current versions, then explicitly scopes every question to those documents. It records their version IDs and hashes in the report. It does not upload, reindex, or modify source files. Each question starts its own conversation. Normal Chat runs are saved by the API. Calls use the configured models/API key, with normal embedding and generation charges; no additional grading model is called.

Three questions run concurrently by default. Progress prints as each request finishes. A request error is recorded without stopping the other questions. There are no automatic retries, which avoids silently repeating billed requests. Timeouts may leave a server request running.

At completion, open the printed `report.html` path for all expected answers, actual answers, checks, timings, trace IDs, and cited passages. `results.json` includes complete API responses, corpus versions, usage, and category counts; `results.csv` is a spreadsheet-friendly summary. `responses.jsonl` saves each completed result immediately. Outputs go to a new, git-ignored `evaluation/results/reddit-<UTC timestamp>/` directory.

## Useful commands

```powershell
# View the entire answer key without any API calls or charges.
python .\evaluation\run_crosscheck.py --list

# Rerun a few questions, or just one category.
python .\evaluation\run_crosscheck.py --ids Q02,Q13,Q19
python .\evaluation\run_crosscheck.py --category unanswerable

# Change parallelism, server, or per-request timeout.
python .\evaluation\run_crosscheck.py --workers 4 --timeout 240 --api-url http://localhost:5110

# Offline tests of the runner and a simulated 24-question batch.
python -m unittest discover -s evaluation -p 'test_*.py' -v
```

## Interpreting results

- **PASS:** Required facts and citation presence matched the screening rules. For unanswerable questions, the API explicitly returned `insufficient_evidence`.
- **FAIL:** Required facts/citations were missing, an answerable question was withheld, or an unanswerable question received an answer without an explicit missing-information acknowledgment.
- **REVIEW:** Human judgment is needed. Q19 always requires review after basic checks because it reconciles a changed disclosure. An abstention caused by missing retrieval context or citation/evidence-validation failure is also REVIEW, rather than being counted as a correct abstention. Textual missing-information answers with `abstained=false` need review for unsupported additions.
- **ERROR:** HTTP failure, timeout, or malformed API response.

These are transparent rule-based checks, not a semantic accuracy benchmark. They recognize explicit thousand/million/billion suffixes and a $50,000 base tolerance. Stated rounding precision can increase that tolerance, capped at 0.1% of the expected amount (for example, $1.477 billion correctly rounds $1,476.899 million). Dollar magnitudes are checked separately from profit/loss wording. They do not understand every financial-table convention or establish which period each number describes. They cannot prove that an answer has no contradictory extra statements or that a citation supports its claim. Inspect those issues in the HTML report. Alternate valid wording may fail a regex; review it before editing the dataset rules. Source references are an answer key, not mandatory citation-filename matches, since later filings can validly repeat prior-period figures.

Exit codes: `0` = every selected question passed; `1` = at least one FAIL, REVIEW, or ERROR; `2` = setup/preflight failure. PowerShell exposes the code in `$LASTEXITCODE`. A REVIEW exit is intentional, not a script crash.

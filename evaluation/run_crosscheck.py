"""Run a document-grounded question set against the local RAG API (stdlib only)."""

import argparse
from collections import Counter
from concurrent.futures import ThreadPoolExecutor, as_completed
import csv
from datetime import datetime, timezone
from decimal import Decimal
import html
import json
from pathlib import Path
import re
import sys
import time
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode
from urllib.request import Request, urlopen


ROOT = Path(__file__).resolve().parent
NUMBER = re.compile(
    r"(?<![\w.])(?P<sign>[-\u2212])?\s*\$?\s*"
    r"(?P<number>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)"
    r"\s*(?P<unit>trillion|billion|million|thousand|bn|mm|[bmk])?"
    r"(?!\w)(?!\.\d)(?P<percent>\s*%)?", re.IGNORECASE,
)
SCALES = {"trillion": 10**12, "billion": 10**9, "bn": 10**9, "b": 10**9,
          "million": 10**6, "mm": 10**6, "m": 10**6, "thousand": 1000, "k": 1000}


def request_json(base_url, route, timeout, payload=None):
    data = None if payload is None else json.dumps(payload).encode("utf-8")
    request = Request(base_url.rstrip("/") + route, data=data,
                      headers={"Content-Type": "application/json", "Accept": "application/json"})
    try:
        with urlopen(request, timeout=timeout) as response:
            return json.load(response)
    except HTTPError as error:
        detail = error.read().decode("utf-8", errors="replace")[:1500]
        raise RuntimeError(f"HTTP {error.code} on {route}: {detail}") from error
    except (URLError, TimeoutError, OSError) as error:
        raise RuntimeError(f"Cannot reach {base_url}{route}: {error}") from error


def load_suite(path):
    suite = json.loads(path.read_text(encoding="utf-8"))
    ids = [case["id"] for case in suite["questions"]]
    if len(ids) != len(set(ids)):
        raise ValueError("Dataset contains duplicate question IDs.")
    for case in suite["questions"]:
        if not case["question"] or not case["expected_answer"]:
            raise ValueError(f"{case['id']}: question and expected answer are required.")
        for check in case.get("checks", []):
            if check["type"] == "regex":
                re.compile(check["pattern"], re.IGNORECASE)
            elif check["type"] not in ("money", "percent"):
                raise ValueError(f"Unknown check type: {check['type']}")
        for source in case.get("sources", []):
            if source not in suite["sources"]:
                raise ValueError(f"Unknown source: {source}")
    return suite


def select_documents(suite, base_url, timeout):
    """Pin the entire evaluation to the eleven supplied current document versions."""
    found = {}
    page = 1
    while True:
        route = "/api/documents?" + urlencode({"ticker": suite["ticker"], "pageSize": 100, "page": page})
        batch = request_json(base_url, route, timeout)
        for document in batch["items"]:
            version = document.get("currentVersion") or {}
            filename = version.get("filename")
            if filename in found:
                raise ValueError(f"Multiple indexed documents have filename {filename}; resolve duplicates first.")
            if filename:
                found[filename] = document
        if page * batch["pageSize"] >= batch["totalCount"]:
            break
        page += 1
    documents, problems = [], []
    for source in suite["sources"].values():
        filename = source["filename"]
        document = found.get(filename)
        if document is None:
            problems.append(f"Missing: {filename}")
        elif document["currentVersion"]["status"] != "ready":
            problems.append(f"Not ready ({document['currentVersion']['status']}): {filename}")
        else:
            version = document["currentVersion"]
            documents.append({"documentId": document["documentId"], "filename": filename,
                              "versionId": version["versionId"], "sha256": version.get("sha256")})
    if problems:
        raise ValueError("Corpus preflight failed:\n" + "\n".join(problems)
                         + "\nImport the Reddit folder using scripts/import-folder.ps1, then wait until all 11 files are ready.")
    return documents


def check_fact(check, answer):
    if check["type"] == "regex":
        return re.search(check["pattern"], answer, re.IGNORECASE) is not None
    target = Decimal(str(check["value"]))
    tolerance = Decimal(str(check.get("tolerance", 0)))
    for match in NUMBER.finditer(answer):
        if bool(match["percent"]) != (check["type"] == "percent"):
            continue
        number = Decimal(match["number"].replace(",", ""))
        scale = SCALES.get((match["unit"] or "").lower(), 1)
        digits = max(0, -number.as_tuple().exponent)
        number *= scale
        effective_tolerance = tolerance
        if check["type"] == "money":
            rounding = Decimal("0.5") * scale / (Decimal(10) ** digits)
            effective_tolerance = max(tolerance, min(rounding, abs(target) * Decimal("0.001")))
        # Financial magnitudes are checked separately from the profit/loss wording.
        if abs(number - target) <= effective_tolerance:
            return True
    return False


def grade(case, response):
    if not isinstance(response, dict) or not isinstance(response.get("answer"), str) \
            or not isinstance(response.get("abstained"), bool) \
            or not isinstance(response.get("citations"), list):
        raise ValueError("API response does not match AskResponse (answer, abstained, citations).")
    answer = response["answer"]
    if not case["answerable"]:
        reason = response.get("abstentionReason")
        if response["abstained"] and reason == "insufficient_evidence":
            return "PASS", ["Model explicitly reported insufficient evidence."]
        if response["abstained"]:
            return "REVIEW", [f"Withheld for {reason!r}; this is not a confirmed missing-information answer."]
        if re.search(r"not (?:disclosed|provided|reported|available)|cannot (?:be )?determin|"
                     r"does not (?:disclose|provide)|do not (?:disclose|provide)|"
                     r"insufficient (?:evidence|information)", answer, re.IGNORECASE):
            return "REVIEW", ["Answer describes missing information; inspect for any unsupported added facts."]
        return "FAIL", ["Expected an explicit acknowledgment that the documents cannot answer this."]
    if response["abstained"]:
        return "FAIL", [f"Answerable question was withheld: {response.get('abstentionReason')}"]
    failures = [check["label"] for check in case["checks"] if not check_fact(check, answer)]
    if not response["citations"]:
        failures.append("At least one source citation is required.")
    if failures:
        return "FAIL", failures
    if case.get("manual_review"):
        return "REVIEW", ["Basic checks passed; verify the explanation and sequence of disclosures."]
    return "PASS", ["Required facts and citation presence passed the rule-based checks."]


def run_case(case, documents, base_url, timeout):
    started = time.perf_counter()
    result = {"id": case["id"], "category": case["category"], "question": case["question"],
              "expected_answer": case["expected_answer"], "expected_sources": case.get("sources", []),
              "paraphrase_of": case.get("paraphrase_of")}
    try:
        payload = {"question": case["question"], "mode": "rag", "retrievalEnabled": True,
                   "documentIds": [doc["documentId"] for doc in documents]}
        # A fresh conversation per question prevents prior answers contaminating the run.
        response = request_json(base_url, "/api/chat/ask", timeout, payload)
        result["response"] = response
        result["status"], result["notes"] = grade(case, response)
    except Exception as error:
        result.update(status="ERROR", notes=[str(error)])
    result["seconds"] = round(time.perf_counter() - started, 2)
    return result


def write_reports(output, suite, documents, results, elapsed, base_url):
    counts = dict(Counter(result["status"] for result in results))
    by_category = {category: dict(Counter(r["status"] for r in results if r["category"] == category))
                   for category in dict.fromkeys(r["category"] for r in results)}
    usages = [r.get("response", {}).get("usage") or {} for r in results]
    costs = [usage.get("estimatedGenerationCostUsd") for usage in usages]
    report = {"suite": suite["name"], "created_at": datetime.now(timezone.utc).isoformat(),
              "api_url": base_url, "seconds": round(elapsed, 2), "counts": counts,
              "by_category": by_category, "documents": documents,
              "grading": "Rule-based screening, not semantic correctness or citation-support verification.",
              "usage": {"input_tokens": sum(u.get("inputTokens", 0) for u in usages),
                        "output_tokens": sum(u.get("outputTokens", 0) for u in usages),
                        "known_generation_cost_usd": sum(c for c in costs if c is not None),
                        "responses_without_cost_estimate": sum(c is None for c in costs),
                        "note": "Generation estimates only; excludes query embeddings and missing estimates."},
              "results": results}
    (output / "results.json").write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    with (output / "results.csv").open("w", newline="", encoding="utf-8-sig") as stream:
        writer = csv.DictWriter(stream, fieldnames=["id", "category", "status", "seconds", "question",
                                                   "expected_answer", "actual_answer", "notes", "trace_id"])
        writer.writeheader()
        for result in results:
            response = result.get("response", {})
            writer.writerow({key: result[key] for key in ("id", "category", "status", "seconds", "question", "expected_answer")} |
                            {"actual_answer": response.get("answer", ""), "notes": "; ".join(result["notes"]),
                             "trace_id": response.get("retrievalTraceId", "")})
    esc = lambda value: html.escape(str(value), quote=True)
    sections = []
    for result in results:
        response = result.get("response", {})
        citations = "".join(f"<li>{esc(c.get('filename', ''))}: {esc(c.get('quotedExcerpt', ''))}</li>"
                            for c in response.get("citations", []))
        sections.append(
            f"<details {'open' if result['status'] != 'PASS' else ''}><summary>"
            f"<b class='{esc(result['status'])}'>{esc(result['status'])}</b> {esc(result['id'])} "
            f"[{esc(result['category'])}] {esc(result['question'])}</summary>"
            f"<h3>Expected answer</h3><p>{esc(result['expected_answer'])}</p>"
            f"<h3>Actual answer</h3><pre>{esc(response.get('answer', '(No answer)'))}</pre>"
            f"<p><b>Checks:</b> {esc('; '.join(result['notes']))}</p>"
            f"<p>Time: {result['seconds']}s | Trace: {esc(response.get('retrievalTraceId', ''))}</p>"
            f"<h3>Cited evidence</h3><ul>{citations}</ul></details>")
    (output / "report.html").write_text(
        "<!doctype html><html lang='en'><meta charset='utf-8'><meta name='viewport' content='width=device-width'>"
        "<title>Reddit crosscheck results</title><style>"
        "body{font:16px/1.5 system-ui,sans-serif;max-width:1100px;margin:36px auto;padding:0 20px;color:#202124}"
        "h1{font-size:26px}h3{font-size:16px;margin-bottom:4px}details{border-top:1px solid #ddd;padding:16px 0}"
        "summary{cursor:pointer}pre{white-space:pre-wrap;font:inherit;background:#f5f5f5;padding:12px}"
        ".PASS{color:#176439}.FAIL,.ERROR{color:#ac2323}.REVIEW{color:#7c5100}li{margin-bottom:8px}"
        "</style><h1>Reddit crosscheck results</h1>"
        f"<p>{esc(counts)} | {elapsed:.1f}s | {len(results)} questions</p>"
        "<p>PASS means required facts and citation presence matched simple rules. Check period attribution, "
        "contradictions, and whether cited passages support the answer. REVIEW requires human judgment. "
        "An abstention caused by retrieval or validation failure does not count as a correct missing-information answer.</p>"
        + "".join(sections) + "</html>", encoding="utf-8")
    return report


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dataset", type=Path, default=ROOT / "reddit-crosscheck.json")
    parser.add_argument("--api-url", default="http://localhost:5110")
    parser.add_argument("--workers", type=int, default=3, help="Concurrent questions (default: 3)")
    parser.add_argument("--timeout", type=float, default=180, help="Per-request timeout in seconds")
    parser.add_argument("--ids", help="Comma-separated IDs, e.g. Q01,Q19,Q24")
    parser.add_argument("--category", choices=["direct", "paraphrase", "cross_period", "unanswerable"])
    parser.add_argument("--list", action="store_true", help="Print questions and expected answers; no API calls")
    parser.add_argument("--output", type=Path, help="New results directory; defaults to evaluation/results/reddit-<UTC time>")
    args = parser.parse_args(argv)
    if args.workers < 1 or args.timeout <= 0:
        parser.error("--workers and --timeout must be positive")
    try:
        suite = load_suite(args.dataset)
        cases = suite["questions"]
        if args.ids:
            ids = {value.strip().upper() for value in args.ids.split(",")}
            unknown = ids - {case["id"] for case in cases}
            if unknown:
                raise ValueError(f"Unknown question IDs: {', '.join(sorted(unknown))}")
            cases = [case for case in cases if case["id"] in ids]
        if args.category:
            cases = [case for case in cases if case["category"] == args.category]
        if not cases:
            raise ValueError("No questions selected.")
        if args.list:
            for case in cases:
                print(f"{case['id']} [{case['category']}] {case['question']}\nExpected: {case['expected_answer']}\n")
            return 0
        # Preflight happens before any model requests; a partial corpus would invalidate the test.
        documents = select_documents(suite, args.api_url, min(args.timeout, 15))
        output = (args.output or ROOT / "results" / ("reddit-" + datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ"))).resolve()
        output.mkdir(parents=True, exist_ok=False)
    except (ValueError, KeyError, OSError, RuntimeError) as error:
        print(f"Setup error: {error}\nStart the app with .\\scripts\\dev.ps1 if it is not running.", file=sys.stderr)
        return 2
    print(f"Corpus ready: {len(documents)} filings. Running {len(cases)} questions, {args.workers} at a time.")
    print("Uses the app's configured embedding/generation models and persists normal Chat runs; model charges apply.")
    print(f"Results: {output}", flush=True)
    results, started = [], time.perf_counter()
    with (output / "responses.jsonl").open("w", encoding="utf-8") as checkpoint:
        with ThreadPoolExecutor(max_workers=args.workers) as executor:
            futures = [executor.submit(run_case, case, documents, args.api_url, args.timeout) for case in cases]
            for future in as_completed(futures):
                result = future.result()
                results.append(result)
                checkpoint.write(json.dumps(result, ensure_ascii=False) + "\n")
                checkpoint.flush()
                print(f"[{len(results):02}/{len(cases)}] {result['id']} {result['status']:6} "
                      f"{result['seconds']:6.1f}s - {'; '.join(result['notes'])}", flush=True)
    order = {case["id"]: index for index, case in enumerate(cases)}
    results.sort(key=lambda result: order[result["id"]])
    report = write_reports(output, suite, documents, results, time.perf_counter() - started, args.api_url)
    print("\n" + " | ".join(f"{status}: {report['counts'].get(status, 0)}" for status in ["PASS", "FAIL", "REVIEW", "ERROR"]))
    for category, counts in report["by_category"].items():
        print(f"  {category}: {counts}")
    print(f"Open: {output / 'report.html'}\nData: {output / 'results.json'}\nCSV:  {output / 'results.csv'}")
    return 0 if all(result["status"] == "PASS" for result in results) else 1


if __name__ == "__main__":
    raise SystemExit(main())

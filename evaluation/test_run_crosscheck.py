"""Offline checks; never contacts a model, API, or database."""

import contextlib
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import run_crosscheck as runner


class CrosscheckTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.suite = runner.load_suite(runner.ROOT / "reddit-crosscheck.json")

    def response(self, answer="", abstained=False, reason=None):
        return {"answer": answer, "abstained": abstained, "abstentionReason": reason,
                "citations": [{"filename": "source.md", "quotedExcerpt": "Evidence"}],
                "retrievalTraceId": "test-trace", "usage": {"inputTokens": 10, "outputTokens": 5}}

    def test_answer_key_satisfies_rules_for_all_answerable_questions(self):
        self.assertEqual(24, len(self.suite["questions"]))
        self.assertEqual(11, len(self.suite["sources"]))
        for case in self.suite["questions"]:
            if case["answerable"]:
                with self.subTest(id=case["id"]):
                    status, notes = runner.grade(case, self.response(case["expected_answer"]))
                    self.assertEqual("REVIEW" if case.get("manual_review") else "PASS", status, notes)

    def test_money_accepts_equivalent_units_and_rounding_but_rejects_wrong_scale(self):
        check = {"type": "money", "value": 281184000, "tolerance": 50000}
        for answer in ["$281.184 million", "$281.184 million.", "$281,184,000", "$281,184 thousand", "$281.2m", "$0.281184 billion"]:
            with self.subTest(answer=answer):
                self.assertTrue(runner.check_fact(check, answer))
        for answer in ["$281.184", "$281,184", "$281.184 billion", "281184000%", "$280 million"]:
            with self.subTest(answer=answer):
                self.assertFalse(runner.check_fact(check, answer))

    def test_rounding_to_billions_is_accepted_without_accepting_coarse_wrong_values(self):
        check = {"type": "money", "value": 1476899000, "tolerance": 50000}
        self.assertTrue(runner.check_fact(check, "Nine-month revenue was $1.477 billion."))
        self.assertFalse(runner.check_fact(check, "Nine-month revenue was $1 billion."))
        self.assertFalse(runner.check_fact(check, "Nine-month revenue was $1.478 billion."))

    def test_percentage_is_not_a_money_match(self):
        check = {"type": "percent", "value": 69.4, "tolerance": 0.5}
        self.assertTrue(runner.check_fact(check, "Revenue grew 69%."))
        self.assertFalse(runner.check_fact(check, "Revenue was $69.4 million."))

    def test_checks_require_the_requested_answer_not_optional_explanation(self):
        change = self.suite["questions"][15]
        self.assertEqual("PASS", runner.grade(change, self.response(
            "Annual revenue increased by $902,301 thousand from 2024 to 2025, or 69%."))[0])
        disclosure = self.suite["questions"][18]
        self.assertEqual("REVIEW", runner.grade(disclosure, self.response(
            "No. The Q3 2026 filing continued reporting logged-in and logged-out DAUq."))[0])

    def test_missing_citation_or_fact_fails(self):
        case = self.suite["questions"][1]
        response = self.response(case["expected_answer"])
        response["citations"] = []
        self.assertEqual("FAIL", runner.grade(case, response)[0])
        self.assertEqual("FAIL", runner.grade(case, self.response("Revenue was $281.184 million."))[0])

    def test_unexpected_abstention_fails_answerable_question(self):
        self.assertEqual("FAIL", runner.grade(self.suite["questions"][0],
                         self.response(abstained=True, reason="insufficient_evidence"))[0])

    def test_infrastructure_abstentions_do_not_pass_missing_information_test(self):
        case = self.suite["questions"][19]
        self.assertEqual("PASS", runner.grade(case, self.response(abstained=True, reason="insufficient_evidence"))[0])
        for reason in ["no_context", "invalid_citations", "unsupported_claims", "retrieval_disabled", None]:
            with self.subTest(reason=reason):
                self.assertEqual("REVIEW", runner.grade(case, self.response(abstained=True, reason=reason))[0])
        self.assertEqual("FAIL", runner.grade(case, self.response("Revenue was $4 billion."))[0])
        self.assertEqual("REVIEW", runner.grade(case, self.response("Full-year results are not disclosed."))[0])

    def test_preflight_rejects_missing_corpus(self):
        with patch.object(runner, "request_json", return_value={"items": [], "pageSize": 100, "totalCount": 0}):
            with self.assertRaisesRegex(ValueError, "Corpus preflight failed"):
                runner.select_documents(self.suite, "http://unused", 1)

    def test_request_error_is_recorded_without_crashing_batch(self):
        with patch.object(runner, "request_json", side_effect=RuntimeError("HTTP 503")):
            result = runner.run_case(self.suite["questions"][0], [], "http://unused", 1)
        self.assertEqual("ERROR", result["status"])
        self.assertIn("503", result["notes"][0])

    def test_malformed_response_is_an_error(self):
        with patch.object(runner, "request_json", return_value={"answer": "Incomplete"}):
            result = runner.run_case(self.suite["questions"][0], [], "http://unused", 1)
        self.assertEqual("ERROR", result["status"])

    def test_full_simulated_batch_outputs_all_questions_and_escapes_html(self):
        by_question = {case["question"]: case for case in self.suite["questions"]}
        def fake_api(base_url, route, timeout, payload=None):
            if route.startswith("/api/documents?"):
                return {"pageSize": 100, "totalCount": 11, "items": [
                    {"documentId": source_id, "currentVersion": {"filename": source["filename"],
                        "status": "ready", "versionId": source_id + "-v1", "sha256": "test-hash"}}
                    for source_id, source in self.suite["sources"].items()]}
            self.assertEqual("/api/chat/ask", route)
            self.assertEqual(11, len(payload["documentIds"]))
            self.assertNotIn("conversationId", payload)
            case = by_question[payload["question"]]
            response = self.response(case["expected_answer"], not case["answerable"],
                                     None if case["answerable"] else "insufficient_evidence")
            response["citations"][0]["quotedExcerpt"] = "<script>untrusted document text</script>"
            return response
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory) / "report"
            with patch.object(runner, "request_json", side_effect=fake_api), contextlib.redirect_stdout(io.StringIO()):
                code = runner.main(["--output", str(output)])
            self.assertEqual(1, code)  # Q19 intentionally requires human review.
            report = json.loads((output / "results.json").read_text(encoding="utf-8"))
            self.assertEqual({"PASS": 23, "REVIEW": 1}, report["counts"])
            self.assertEqual(24, len(report["results"]))
            self.assertEqual(24, len((output / "responses.jsonl").read_text(encoding="utf-8").splitlines()))
            markup = (output / "report.html").read_text(encoding="utf-8")
            self.assertNotIn("<script>", markup)
            self.assertIn("&lt;script&gt;", markup)
            self.assertTrue((output / "results.csv").is_file())


if __name__ == "__main__":
    unittest.main()

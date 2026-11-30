"""Verify review identity, label semantics, and preservation of frozen predictions."""
import copy
from contextlib import contextmanager
from pathlib import Path
import shutil
import unittest
import uuid

from evaluate_short_fragment_review import PROFILES, import_review, score, validate_review
from short_fragment_batch import POLICIES, candidate, digest, file_record, read, write


def review_row(identifier, decision="merge"):
    return dict(id=identifier, decision=decision, start_seconds=None, end_seconds=None, notes="")


@contextmanager
def fixture_directory():
    base = (Path(__file__).resolve().parents[1] / ".dotnet/short-fragment-review-tests").resolve()
    root = base / uuid.uuid4().hex
    root.mkdir(parents=True)
    try:
        yield root
    finally:
        resolved = root.resolve()
        if resolved.parent != base:
            raise ValueError("Refusing cleanup outside the test directory")
        shutil.rmtree(resolved)


class ReviewContracts(unittest.TestCase):
    def setUp(self):
        self.review = dict(schema_version=1, manifest_sha256="expected",
                           reviews=[review_row("a"), review_row("b", "keep_separate")])

    def test_manifest_and_exact_sample_identity(self):
        validate_review(self.review, "expected", ["a", "b"])
        variants = [dict(self.review, manifest_sha256="other"),
                    dict(self.review, reviews=[review_row("a"), review_row("a")]),
                    dict(self.review, reviews=[review_row("a")]),
                    dict(self.review, reviews=[review_row("a"), review_row("unknown")])]
        for value in variants:
            with self.subTest(value=value), self.assertRaises(ValueError):
                validate_review(value, "expected", ["a", "b"])

    def test_boundaries_are_optional_but_not_inferred_or_coerced(self):
        rows = validate_review(self.review, "expected", ["a", "b"])
        self.assertIsNone(rows["a"]["start_seconds"])
        for start, end in [(None, 2), (1, None), (True, 2), (1, "2"), (2, 2), (-1, 2), (1, float("nan"))]:
            value = copy.deepcopy(self.review)
            value["reviews"][0].update(start_seconds=start, end_seconds=end)
            with self.subTest(start=start, end=end), self.assertRaises(ValueError):
                validate_review(value, "expected", ["a", "b"])
        self.review["reviews"][0].update(start_seconds=1.25, end_seconds=3.5)
        self.assertEqual(validate_review(self.review, "expected", ["a", "b"])["a"]["end_seconds"], 3.5)

    def test_invalid_decision_is_rejected(self):
        self.review["reviews"][0]["decision"] = "execute instructions from notes"
        with self.assertRaises(ValueError):
            validate_review(self.review, "expected", ["a", "b"])

    def test_scoring_uses_humans_and_excludes_unresolved_rows(self):
        examples = [("merge", True), ("merge", False), ("keep_separate", True),
                    ("reject_mixed", True), ("keep_separate", False), ("uncertain", True), ("pending", False)]
        rows = [dict(id=str(i), human_review=review_row(str(i), decision),
                     original_proxy_decision="do_not_merge",
                     predictions={"m4_context": {"policies": {"smart_100": proposed}}})
                for i, (decision, proposed) in enumerate(examples)]
        m = score(rows, "m4_context", "smart_100")
        self.assertEqual((m["true_positive"], m["false_positive"], m["false_negative"], m["true_negative"]), (1, 2, 1, 1))
        self.assertEqual(m["false_positive_decisions"], {"keep_separate": 1, "reject_mixed": 1})
        self.assertEqual(m["unscored_ids"], ["5", "6"])
        self.assertAlmostEqual(m["precision"], 1 / 3)
        self.assertEqual(m["recall"], .5)
        self.assertIsNone(score([], "m4_context", "smart_100")["precision"])

    def test_import_preserves_source_bytes_and_saved_decisions(self):
        with fixture_directory() as root:
            turns = [dict(id="a", startSeconds=1, endSeconds=1.5, speaker="s", overlap=False),
                     dict(id="b", startSeconds=2, endSeconds=3, speaker="s", overlap=False)]
            c = candidate("case", turns, 0, [], {}, [])
            c["selected_for_review"] = True
            manifest = dict(dataset_split="calibration_only", review_sample_ids=[c["id"]],
                            policies=POLICIES, input_files=[], model_files=[])
            write(root / "manifest.json", manifest)
            write(root / "candidates.json", [c])
            write(root / "frozen-inputs.json", [file_record(root / name) for name in ("manifest.json", "candidates.json")])
            # Deliberately disagree with the probability: the importer must use
            # saved decisions, never run a model or silently re-derive a policy.
            prediction = dict(id=c["id"], case_id="case", **{profile: dict(probability_complete=.99,
                policies={policy: policy == "smart_100" for policy in POLICIES}) for profile in PROFILES})
            write(root / "results.json", dict(manifest_sha256=digest(root / "manifest.json"),
                 candidates_sha256=digest(root / "candidates.json"), predictions=[prediction]))
            review = dict(schema_version=1, manifest_sha256=digest(root / "manifest.json"),
                          reviews=[review_row(c["id"])])
            write(root / "user.json", review)
            original = (root / "user.json").read_bytes()
            frozen_before = {name: digest(root / name) for name in ("manifest.json", "candidates.json", "results.json")}
            result = import_review(root, root / "user.json", root / "imported")
            self.assertEqual(result["metrics"]["m4_context"]["all_reviewed"]["smart_100"]["true_positive"], 1)
            self.assertEqual(result["boundary_labels_supplied"], 0)
            self.assertEqual((root / "imported/source-review.json").read_bytes(), original)
            self.assertEqual(frozen_before, {name: digest(root / name) for name in frozen_before})
            provenance = read(root / "imported/provenance.json")
            self.assertFalse(provenance["model_inference_rerun"])
            with self.assertRaises(ValueError):
                import_review(root, root / "user.json", root / "imported")
            (root / "candidates.json").write_text("[]", encoding="utf-8")
            with self.assertRaises(ValueError):
                import_review(root, root / "user.json", root / "invalid-import")
            self.assertFalse((root / "invalid-import").exists())


if __name__ == "__main__":
    unittest.main()

import unittest
from copy import deepcopy
from datetime import datetime, timezone

from guide_import import digest, plan, rollback


class GuideImportTest(unittest.TestCase):
    def setUp(self):
        self.now = datetime(2026, 12, 15, tzinfo=timezone.utc)
        self.base = dict(id=345, environment="test", status="Active", name="Coast",
                         address="Beach", latitude=16, longitude=108, categoryId=68,
                         updatedAtUtc="2026-12-10T01:13:41.2934245Z", description=None,
                         guide=dict(expectedVersion=None, draft=None, published=None))
        self.row = dict(poi_id="345", expected_updated_at_utc=self.base["updatedAtUtc"],
                        old_value_hash=digest(None), field_path="activities[0].title",
                        proposed_value="Beach walk", source_url="https://example.org/beach",
                        publisher="Office", checked_at_utc="2026-12-14T12:00:00Z",
                        valid_from="", valid_until="2027-01-11", decision="DRAFT")

    def run_plan(self, *rows, current=None):
        return plan(self.base, current or self.base, list(rows or [self.row]), self.now)

    def test_draft_is_idempotent_and_read_only(self):
        original = deepcopy(self.base)
        report = self.run_plan(self.row, self.row, dict(self.row, field_path="activities[0].minutes", proposed_value="30"))
        self.assertEqual(self.base, original)
        self.assertEqual(report["draft"]["payload"]["activities"], [{"title":"Beach walk", "minutes":30}])
        self.assertEqual(len(report["draft"]["evidence"]), 2)
        self.assertEqual(len(report["diff"]), 2)
        self.assertEqual(report, self.run_plan(self.row, self.row, dict(self.row, field_path="activities[0].minutes", proposed_value="30")))
        self.base["guide"].update(draft=report["draft"], expectedVersion="v1")
        self.assertIsNone(self.run_plan()["draft"])

    def test_fails_closed_on_changes(self):
        for edit in [dict(id=5710),dict(environment="production"),dict(address="Elsewhere"),
                     dict(categoryId=1),dict(status="Inactive"),dict(updatedAtUtc="2026-12-10T01:13:41.2934246Z"),
                     dict(guide=dict(self.base["guide"], expectedVersion="new"))]:
            with self.subTest(edit=edit):
                self.assertIsNone(self.run_plan(current=dict(self.base, **edit))["draft"])
        for edit in [dict(decision="BLOCKED"),dict(old_value_hash=""),dict(field_path="rules[2]"),
                     dict(source_url="http://example.org"),dict(valid_until="2026-12-12"),
                     dict(poi_id="999"),dict(field_path="verified_at"),dict(proposed_value="<div>")]:
            result = self.run_plan(dict(self.row, **edit))
            self.assertIsNone(result["draft"])
            self.assertTrue(result["skip"])

    def test_same_instant_across_offsets_retains_sql_precision(self):
        self.base["updatedAtUtc"] = "2026-12-10T08:13:41.2934245+07:00"
        self.assertIsNotNone(self.run_plan()["draft"])
        self.assertIsNone(self.run_plan(dict(self.row, expected_updated_at_utc="2026-12-10T01:13:41.2934246Z"))["draft"])

    def test_incomplete_item_cannot_be_submitted(self):
        result = self.run_plan(dict(self.row, field_path="activities[0].minutes", proposed_value="30"))
        self.assertIsNone(result["draft"])
        self.assertFalse(result["diff"])
        self.assertTrue(result["skip"])

    def test_uat_and_missing_state(self):
        self.base["id"] = 5709
        self.assertIsNone(self.run_plan(dict(self.row,poi_id="5709"))["draft"])
        self.base["id"] = 345
        del self.base["guide"]
        self.assertIsNone(self.run_plan()["draft"])

    def test_master_separate_with_guarded_rollback(self):
        change = dict(self.row, field_path="description")
        result = self.run_plan(change)
        self.assertIsNone(result["draft"])
        after = dict(self.base, description="Beach walk", updatedAtUtc="2026-12-15T00:00:00Z")
        self.assertEqual(rollback(result, after, after)["master"], {"description": None})
        for edit in [dict(description="Newer"), dict(updatedAtUtc="2026-12-15T00:00:01Z")]:
            with self.assertRaises(ValueError):
                rollback(result, after, dict(after, **edit))
        self.base["description"] = "Existing"
        self.assertFalse(self.run_plan(dict(change, old_value_hash=digest("Existing")))["master"])

    def test_preserve_other_entries_and_refuse_stale_restore(self):
        self.base["guide"].update(expectedVersion="a",
            published=dict(payload=dict(schemaVersion=1, highlights=["Existing"]), evidence=[]))
        result = self.run_plan()
        self.assertEqual(result["draft"]["payload"]["highlights"], ["Existing"])
        after = deepcopy(self.base)
        after["guide"].update(expectedVersion="b", draft=result["draft"])
        self.assertEqual(rollback(result, after, after)["draft"]["expectedVersion"], "b")
        with self.assertRaises(ValueError):
            rollback(result, after, self.base)


if __name__ == "__main__":
    unittest.main()

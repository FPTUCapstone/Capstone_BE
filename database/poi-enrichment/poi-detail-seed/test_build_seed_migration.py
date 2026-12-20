"""Run from this folder: python -B -m unittest test_build_seed_migration.py"""
import copy
import json
import unittest
from pathlib import Path

import build_seed_migration as seed

HERE = Path(__file__).resolve().parent


class SeedDataTests(unittest.TestCase):
    def setUp(self):
        self.data = seed.load(HERE)

    def errors_after(self, change):
        data = copy.deepcopy(self.data)
        change(data)
        return seed.validate(data)

    def poi(self, data, poi_id):
        return next(p for p in data["curated"]["pois"] if p["id"] == poi_id)

    def test_shipped_data_is_valid(self):
        self.assertEqual(seed.validate(self.data), [])

    def test_every_curated_poi_needs_an_active_snapshot(self):
        def drop(data):
            del data["snapshots"][13]
        self.assertTrue(any("13" in e and "snapshot" in e for e in self.errors_after(drop)))

        def inactive(data):
            data["snapshots"][13]["status"] = "Inactive"
        self.assertTrue(any("13" in e and "Active" in e for e in self.errors_after(inactive)))

    def test_every_guide_item_needs_a_known_source(self):
        def missing(data):
            del self.poi(data, 1)["guide"]["highlights"][0]["src"]
        self.assertTrue(any("highlights[0]" in e for e in self.errors_after(missing)))

        def unknown(data):
            self.poi(data, 1)["guide"]["highlights"][0]["src"] = "NOPE"
        self.assertTrue(any("NOPE" in e for e in self.errors_after(unknown)))

    def test_sources_must_be_public_https_without_query_or_fragment(self):
        for url in ["http://chammuseum.vn/ve-tham-quan/", "https://chammuseum.vn/?a=1", "https://chammuseum.vn/#x",
                    "https://localhost/x", "https://chammuseum.vn/a b"]:
            def bad(data, url=url):
                data["curated"]["sources"]["CHAM_TICKET"]["url"] = url
            self.assertTrue(any("CHAM_TICKET" in e for e in self.errors_after(bad)), url)

    def test_text_rules(self):
        def angle(data):
            self.poi(data, 1)["guide"]["highlights"][0]["text"] = "<b>bold</b>"
        self.assertTrue(self.errors_after(angle))

        def long_tips(data):
            self.poi(data, 1)["visitTips"] = "a" * 1001
        self.assertTrue(any("visitTips" in e for e in self.errors_after(long_tips)))

        def carriage_return(data):
            self.poi(data, 1)["visitTips"] = "a\r\nb"
        self.assertTrue(any("visitTips" in e for e in self.errors_after(carriage_return)))

        def long_category_tip(data):
            data["categoryTips"]["tips"]["68"] = "b" * 1001
        self.assertTrue(any("68" in e for e in self.errors_after(long_category_tip)))

    def test_phone_follows_the_domain_normalisation(self):
        for phone in ["0236 3574 80x", "12345", "+84 236 +3574801", "0" * 16]:
            def bad(data, phone=phone):
                self.poi(data, 1)["phone"] = phone
            self.assertTrue(any("phone" in e for e in self.errors_after(bad)), phone)
        self.assertEqual(seed.normalize_phone("0236  3574 801"), "0236 3574 801")

    def test_website_must_be_https(self):
        def bad(data):
            self.poi(data, 1)["website"] = "ftp://chammuseum.vn"
        self.assertTrue(any("website" in e for e in self.errors_after(bad)))

    def test_hours_must_be_ordered_times(self):
        def bad(data):
            self.poi(data, 1)["hours"] = {"open": "17:00", "close": "07:00"}
        self.assertTrue(any("hours" in e for e in self.errors_after(bad)))

    def test_guide_payload_matches_the_backend_contract(self):
        payload, evidence = seed.guide_payload(self.poi(self.data, 1), self.data["curated"])
        self.assertEqual(payload["schemaVersion"], 1)
        self.assertEqual(payload["highlights"][0], self.poi(self.data, 1)["guide"]["highlights"][0]["text"])
        price = payload["prices"][0]
        self.assertEqual((price["currency"], price["amountMin"], price["unit"]), ("VND", 60000, "người"))
        self.assertEqual(price["validUntil"], "2027-01-18T00:00:00+00:00")
        self.assertNotIn("amountMax", price)
        self.assertEqual(payload["activities"][0]["title"], "Nghe thuyết minh điện tử qua chamaudio.com")
        self.assertNotIn("minutes", payload["activities"][0])
        paths = [e["fieldPath"] for e in evidence]
        self.assertEqual(len(paths), len(set(paths)))
        self.assertIn("highlights[0]", paths)
        self.assertIn("faq[0]", paths)
        self.assertTrue(all(e["url"].startswith("https://") for e in evidence))

    def test_rendering_is_deterministic_and_escapes_quotes(self):
        def quote(data):
            self.poi(data, 1)["visitTips"] = "Đừng quên 'vé'"
        data = copy.deepcopy(self.data)
        quote(data)
        sql = seed.render_forward(data)
        self.assertIn("N'Đừng quên ''vé'''", sql)
        self.assertEqual(sql, seed.render_forward(data))

    def test_print_statements_hold_no_subquery(self):
        # SQL Server rejects a subquery inside PRINT ("Only scalar expressions are allowed").
        for sql in (seed.render_forward(self.data), seed.render_rollback(self.data)):
            for line in sql.splitlines():
                if line.lstrip().startswith("PRINT"):
                    self.assertNotIn("SELECT", line.upper(), line)

    def test_generated_files_are_up_to_date(self):
        forward, rollback, guides = seed.output_paths(HERE)
        self.assertEqual(forward.read_text(encoding="utf-8"), seed.render_forward(self.data))
        self.assertEqual(rollback.read_text(encoding="utf-8"), seed.render_rollback(self.data))
        self.assertEqual(json.loads(guides.read_text(encoding="utf-8")), seed.guides_document(self.data))


if __name__ == "__main__":
    unittest.main()

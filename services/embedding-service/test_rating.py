import csv
import importlib.util
import tempfile
import unittest
from pathlib import Path

SPEC = importlib.util.spec_from_file_location(
    'rating', Path(__file__).resolve().parents[2] / 'tools' / 'semantic-poc' / 'v2' / 'rating.py')
rating = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(rating)


class RatingTests(unittest.TestCase):
    def test_kappa_known_values(self):
        self.assertEqual(rating.weighted_kappa([0, 1, 2, 3, 0, 3], [0, 1, 2, 3, 0, 3]), 1.0)
        self.assertLess(rating.weighted_kappa([0, 0, 3, 3], [3, 3, 0, 0]), 0)
        near = rating.weighted_kappa([0, 1, 2, 3, 0, 3], [0, 1, 3, 3, 0, 2])
        far = rating.weighted_kappa([0, 1, 2, 3, 0, 3], [0, 1, 0, 3, 0, 0])
        self.assertGreater(near, far)  # quadratic weights punish large disagreements more

    def test_sheet_is_blind_and_complete(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'sheet.csv'
            self.assertEqual(rating.main(['x', 'sheet', str(path)]), 0)
            with path.open(encoding='utf-8-sig', newline='') as handle:
                rows = list(csv.DictReader(handle))
            self.assertEqual(set(rows[0]), set(rating.FIELDS))
            self.assertEqual(len(rows), 47 * 12)
            self.assertTrue(all(r['grade'] == '' for r in rows))
            self.assertFalse({'group', 'reason', 'relevance'} & set(rows[0]))

    def test_incomplete_sheet_rejected(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'sheet.csv'
            rating.main(['x', 'sheet', str(path)])
            with self.assertRaises(ValueError):
                rating.read_sheet(path)


if __name__ == '__main__':
    unittest.main()

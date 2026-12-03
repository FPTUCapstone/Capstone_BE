"""Schema, coverage and v1-immutability tests for the TM70 label set v2 (AI-authored draft)."""
import hashlib
import json
import unittest
from collections import Counter, defaultdict
from pathlib import Path

POC = Path(__file__).resolve().parents[2] / 'tools' / 'semantic-poc'
V2 = POC / 'v2' / 'queries.v2.json'

# Normalised-newline SHA-256 of the frozen v1 fixtures (spec section 8.4).
V1_HASHES = {
    'queries.json': '8dd5c0797fa3da12e1bd4a1c8021efa4a77add0653d0c7e3dbfe576d6a4afd08',
    'tours.json': '4bef9833e277ab7d04cd92b0debf85062871302f382415dd8baa7aa58dd95c1d',
    'demo.py': '4b74c89808fa0e5096b41c00aa93c20655f45783b766dc187dada07cdb891a3b',
}
GROUP_MINIMUM = {
    'g1-no-accent-typo': 3, 'g2-place-variant': 3, 'g3-destination-field': 3,
    'g4-travel-style': 3, 'g5-long-multi-intent': 3,
    'g7-no-inference': 3, 'g8-irrelevant': 5, 'g9-operator-exact': 3,
}  # g6 (English / mixed language) is deferred by the approved spec.
OPERATOR_GROUP = 'g9-operator-exact'


def load():
    return json.loads(V2.read_text(encoding='utf-8'))


def tours():
    return json.loads((POC / 'tours.json').read_text(encoding='utf-8-sig'))


class LabelV2Tests(unittest.TestCase):
    def test_marked_as_not_independently_validated(self):
        data = load()
        self.assertFalse(data['independentlyValidated'])
        self.assertEqual(data['author'], 'AI')

    def test_ids_unique_and_tours_exist(self):
        ids = {str(t['id']) for t in tours()}
        seen = set()
        for q in load()['queries']:
            self.assertNotIn(q['id'], seen)
            seen.add(q['id'])
            self.assertTrue(q['query'].strip())
            for tour_id in q['relevance']:
                self.assertIn(tour_id, ids, q['id'])

    def test_grades_in_range_and_reason_present(self):
        for q in load()['queries']:
            self.assertTrue(q['reason'].strip(), q['id'])
            for grade in q['relevance'].values():
                self.assertIn(grade, (0, 1, 2, 3), q['id'])

    def test_operator_lookup_is_binary(self):
        for q in load()['queries']:
            if q['group'] == OPERATOR_GROUP:
                self.assertTrue(set(q['relevance'].values()) <= {0, 3}, q['id'])

    def test_empty_expectation_queries_have_no_relevant_tour(self):
        for q in load()['queries']:
            if q.get('expectEmpty'):
                self.assertFalse(any(v > 0 for v in q['relevance'].values()), q['id'])

    def test_group_minimums(self):
        counts = Counter(q['group'] for q in load()['queries'])
        for group, minimum in GROUP_MINIMUM.items():
            self.assertGreaterEqual(counts[group], minimum, group)
        self.assertEqual(set(counts) - set(GROUP_MINIMUM), set(), 'unknown or deferred group present')

    def test_every_tour_is_an_answer_for_at_least_two_queries(self):
        answers = defaultdict(set)
        for q in load()['queries']:
            for tour_id, grade in q['relevance'].items():
                if grade >= 2:
                    answers[tour_id].add(q['id'])
        for t in tours():
            self.assertGreaterEqual(len(answers[str(t['id'])]), 2, t['title'])

    def test_every_tour_has_a_non_operator_answer_query(self):
        answers = defaultdict(set)
        for q in load()['queries']:
            if q['group'] == OPERATOR_GROUP:
                continue
            for tour_id, grade in q['relevance'].items():
                if grade >= 2:
                    answers[tour_id].add(q['id'])
        for t in tours():
            self.assertGreaterEqual(len(answers[str(t['id'])]), 1, t['title'])

    def test_v1_fixtures_unchanged(self):
        for name, expected in V1_HASHES.items():
            content = (POC / name).read_bytes().replace(b'\r\n', b'\n')
            self.assertEqual(hashlib.sha256(content).hexdigest(), expected, name)


if __name__ == '__main__':
    unittest.main()

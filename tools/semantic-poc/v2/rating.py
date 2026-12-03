"""Blind rating sheet generator and inter-rater agreement for label set v2.

  python rating.py sheet  OUT.csv              blank sheet: query x tour pairs, no AI labels, no model output
  python rating.py kappa  A.csv B.csv OUT.csv  quadratic-weighted kappa + adjudication sheet of disagreements

The sheet intentionally omits group names, AI grades and reasons so raters are not anchored.
"""
import csv
import json
import random
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
POC = HERE.parent
GRADES = (0, 1, 2, 3)
FIELDS = ['query_id', 'query', 'tour_id', 'title', 'destinations', 'operator', 'grade', 'note']


def pairs():
    tours = json.loads((POC / 'tours.json').read_text(encoding='utf-8-sig'))
    queries = json.loads((HERE / 'queries.v2.json').read_text(encoding='utf-8'))['queries']
    order = list(range(len(queries)))
    random.Random(2026).shuffle(order)  # fixed shuffle: no grouping hints
    for i in order:
        q = queries[i]
        for t in tours:
            yield {'query_id': q['id'], 'query': q['query'], 'tour_id': t['id'], 'title': t['title'],
                   'destinations': '; '.join(t['destinations']), 'operator': t['operator'], 'grade': '', 'note': ''}


def weighted_kappa(a, b, categories=GRADES):
    """Quadratic-weighted Cohen's kappa for two equal-length lists of ordinal grades."""
    if len(a) != len(b) or not a:
        raise ValueError('Rating lists must be non-empty and of equal length')
    k, n = len(categories), len(a)
    index = {c: i for i, c in enumerate(categories)}
    observed = [[0] * k for _ in range(k)]
    for x, y in zip(a, b):
        observed[index[x]][index[y]] += 1
    row = [sum(r) for r in observed]
    col = [sum(observed[i][j] for i in range(k)) for j in range(k)]
    weight = lambda i, j: ((i - j) / (k - 1)) ** 2
    obs = sum(weight(i, j) * observed[i][j] for i in range(k) for j in range(k)) / n
    exp = sum(weight(i, j) * row[i] * col[j] for i in range(k) for j in range(k)) / (n * n)
    if exp == 0:
        return 1.0 if obs == 0 else 0.0
    return 1 - obs / exp


def read_sheet(path):
    with open(path, encoding='utf-8-sig', newline='') as handle:
        rows = list(csv.DictReader(handle))
    result = {}
    for row in rows:
        grade = row['grade'].strip()
        if grade == '' or int(grade) not in GRADES:
            raise ValueError(f"Missing or invalid grade for {row['query_id']}/{row['tour_id']} in {path}")
        result[(row['query_id'], row['tour_id'])] = (int(grade), row['note'])
    return rows, result


def main(argv):
    if len(argv) == 3 and argv[1] == 'sheet':
        with open(argv[2], 'w', encoding='utf-8-sig', newline='') as handle:
            writer = csv.DictWriter(handle, FIELDS)
            writer.writeheader()
            writer.writerows(pairs())
        return 0
    if len(argv) == 5 and argv[1] == 'kappa':
        rows_a, a = read_sheet(argv[2])
        _, b = read_sheet(argv[3])
        if a.keys() != b.keys():
            raise ValueError('The two sheets cover different query/tour pairs')
        keys = [(r['query_id'], r['tour_id']) for r in rows_a]
        kappa = weighted_kappa([a[k][0] for k in keys], [b[k][0] for k in keys])
        exact = sum(a[k][0] == b[k][0] for k in keys) / len(keys)
        print(f'pairs={len(keys)} exact_agreement={exact:.3f} weighted_kappa={kappa:.3f}')
        by_key = {(r['query_id'], r['tour_id']): r for r in rows_a}
        with open(argv[4], 'w', encoding='utf-8-sig', newline='') as handle:
            writer = csv.DictWriter(handle, FIELDS[:6] + ['grade_a', 'note_a', 'grade_b', 'note_b', 'final_grade', 'final_reason'])
            writer.writeheader()
            for k in keys:
                if a[k][0] != b[k][0]:
                    r = by_key[k]
                    writer.writerow({**{f: r[f] for f in FIELDS[:6]}, 'grade_a': a[k][0], 'note_a': a[k][1],
                                     'grade_b': b[k][0], 'note_b': b[k][1], 'final_grade': '', 'final_reason': ''})
        return 0
    print(__doc__)
    return 2


if __name__ == '__main__':
    raise SystemExit(main(sys.argv))

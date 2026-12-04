"""Compares lexical / semantic / hybrid on the AI-authored label set v2.

Uses an isolated tm70_poc_* Qdrant collection built from the synthetic 12-tour fixture (never SQL or
production data) and deletes it afterwards. Hybrid = reciprocal rank fusion (k=60, same as
DevTourSearch:RrfK) over the full semantic ranking and the lexical ranking.
Labels are NOT independently validated; results are reference figures only.
"""
import argparse
import json
import math
import random
import statistics
import sys
import uuid
from pathlib import Path

HERE = Path(__file__).resolve().parent
POC = HERE.parent
sys.path.insert(0, str(POC))
import demo  # noqa: E402  (reuses the frozen v1 indexer, embed client and lexical comparator)

MODES = ('lexical', 'semantic', 'hybrid')
RRF_K = 60


def rrf(rankings):
    scores = {}
    for ranking in rankings:
        for position, tour_id in enumerate(ranking):
            scores[tour_id] = scores.get(tour_id, 0) + 1 / (RRF_K + position + 1)
    return [t for t, _ in sorted(scores.items(), key=lambda x: (-x[1], x[0]))]


def query_metrics(ranking, relevance):
    graded = {int(k): v for k, v in relevance.items() if v > 0}
    if not graded:
        return None
    top = ranking[:5]
    dcg = sum((2 ** graded.get(t, 0) - 1) / math.log2(i + 2) for i, t in enumerate(top))
    ideal = sum((2 ** g - 1) / math.log2(i + 2)
                for i, g in enumerate(sorted(graded.values(), reverse=True)[:5]))
    answers = {t for t, g in graded.items() if g >= 2}
    rr = next((1 / (i + 1) for i, t in enumerate(ranking) if t in answers), 0.0)
    return {'ndcg@5': dcg / ideal, 'recall@5': len(set(top) & graded.keys()) / len(graded),
            'precision@5': len(set(top) & graded.keys()) / 5, 'mrr': rr}


def mean_ci(rows, metric, rng, resamples=2000):
    values = [r[metric] for r in rows]
    if not values:
        return None
    means = sorted(statistics.mean(rng.choice(values) for _ in values) for _ in range(resamples))
    return {'mean': statistics.mean(values), 'ci95': [means[int(.025 * resamples)], means[int(.975 * resamples) - 1]],
            'n': len(values)}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--embedding', default='http://127.0.0.1:8017')
    parser.add_argument('--qdrant', default='http://127.0.0.1:6337')
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    tours = json.loads((POC / 'tours.json').read_text(encoding='utf-8-sig'))
    data = json.loads((HERE / 'queries.v2.json').read_text(encoding='utf-8'))
    collection = 'tm70_poc_' + uuid.uuid4().hex
    rows, cosines = [], {'answer': [], 'zero': []}
    top_scores_empty = []
    result = {'status': 'unavailable', 'labels': 'AI-authored draft, NOT independently validated',
              'modelVersion': demo.VERSION, 'fixtureCount': len(tours), 'queryCount': len(data['queries'])}
    try:
        demo.index(args.embedding, args.qdrant, collection, tours)
        for q in data['queries']:
            vector, _ = demo.embed(args.embedding, q['query'], 'query')
            points = demo.http(args.qdrant, f'collections/{collection}/points/query',
                               {'query': vector, 'limit': len(tours) + 1, 'params': {'exact': True}})['result']['points']
            scored = sorted(((int(p['id']), p['score']) for p in points), key=lambda x: (-x[1], x[0]))
            semantic = [t for t, _ in scored]
            lexical = demo.lexical(q['query'], tours)
            rankings = {'lexical': lexical, 'semantic': semantic, 'hybrid': rrf([semantic, lexical])}
            rel = {int(k): v for k, v in q['relevance'].items()}
            if q.get('expectEmpty'):
                top_scores_empty.append({'id': q['id'], 'query': q['query'], 'topCosine': scored[0][1],
                                         'lexicalReturned': len(lexical), 'semanticReturned': len(semantic)})
            if not q.get('excludeFromMetrics'):
                for tour_id, score in scored:
                    grade = rel.get(tour_id)
                    if grade is not None and grade >= 2:
                        cosines['answer'].append(score)
                    elif not q.get('expectEmpty') and grade in (0, None) and q['relevance']:
                        cosines['zero'].append(score)
                    elif q.get('expectEmpty'):
                        cosines['zero'].append(score)
            rows.append({'id': q['id'], 'group': q['group'], 'query': q['query'], 'rankings': rankings,
                         'metrics': {m: query_metrics(r, rel) for m, r in rankings.items()}
                                    if not q.get('excludeFromMetrics') else {m: None for m in MODES},
                         'noFilter': q.get('expectNoFilter', False), 'rel': rel})
        rng = random.Random(70)
        summary = {}
        for scope in ['ALL'] + sorted({r['group'] for r in rows}):
            subset = [r for r in rows if scope == 'ALL' or r['group'] == scope]
            summary[scope] = {}
            for mode in MODES:
                scored_rows = [r['metrics'][mode] for r in subset if r['metrics'][mode]]
                summary[scope][mode] = {m: mean_ci(scored_rows, m, rng)
                                        for m in ('ndcg@5', 'recall@5', 'precision@5', 'mrr')}
        result['summary'] = summary
        result['emptyExpectation'] = {
            'queries': top_scores_empty,
            'lexicalReturnRate': sum(1 for t in top_scores_empty if t['lexicalReturned']) / len(top_scores_empty),
            'semanticReturnRate': sum(1 for t in top_scores_empty if t['semanticReturned']) / len(top_scores_empty),
            'note': 'Semantic search has no threshold in the PoC, so it always returns the whole corpus.'}
        def dist(values):
            values = sorted(values)
            return {'n': len(values), 'min': values[0], 'p25': values[len(values) // 4],
                    'median': statistics.median(values), 'p75': values[3 * len(values) // 4], 'max': values[-1]}
        result['cosineDistribution'] = {'grade>=2': dist(cosines['answer']), 'grade0_or_unlabelled_on_labelled_or_empty_queries': dist(cosines['zero'])}
        result['noFilterQueries'] = [{'id': r['id'], 'query': r['query'], 'semanticTop3': r['rankings']['semantic'][:3],
                                      'hybridTop3': r['rankings']['hybrid'][:3], 'rel': r['rel']}
                                     for r in rows if r['noFilter']]
        result['perQuery'] = [{k: r[k] for k in ('id', 'group', 'query')} |
                              {'semanticTop5': r['rankings']['semantic'][:5], 'lexicalTop5': r['rankings']['lexical'][:5],
                               'hybridTop5': r['rankings']['hybrid'][:5],
                               'ndcg@5': {m: (r['metrics'][m] or {}).get('ndcg@5') for m in MODES}} for r in rows]
        result['status'] = 'measured'
    except Exception as error:  # noqa: BLE001 - evidence must record any failure honestly
        result['error'] = f'{type(error).__name__}: {error}'
    finally:
        cleanup = {}
        demo.cleanup_collection(args.qdrant, collection, cleanup)
        result['cleanup'] = cleanup.get('cleanup')
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(result, ensure_ascii=False, indent=1), encoding='utf-8')
    print(json.dumps({k: result.get(k) for k in ('status', 'error', 'cleanup')}))
    return 0 if result['status'] == 'measured' else 1


if __name__ == '__main__':
    raise SystemExit(main())

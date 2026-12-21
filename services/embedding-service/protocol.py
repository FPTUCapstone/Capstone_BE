"""Shared PoC v1 and production v2 content contracts. No inference substitute exists in this module."""
import hashlib
import math
import unicodedata

MODEL = 'intfloat/multilingual-e5-small'
REVISION = 'fd1525a9fd15316a2d503bf26ab031a61d056e98'
VERSION = f'{MODEL}@{REVISION}:mean-pool-l2-512-v1'
DOCUMENT_SCHEMA_V2 = 'tour-doc-v2'
INDEX_CONTRACT_VERSION_V2 = f'{VERSION}+{DOCUMENT_SCHEMA_V2}'
DIMENSIONS = 384
MAX_CORPUS = 256
MAX_HIGHLIGHTS_LENGTH = 400
MAX_DESCRIPTION_LENGTH = 700
MAX_EMBEDDING_TEXT_LENGTH = 1800


def nfc(value):
    return unicodedata.normalize('NFC', value)


def _frame(value):
    return f'{len(value.encode("utf-8"))}:{value}'


def passage_text(title, destinations, operator):
    names = sorted(set(nfc(x) for x in destinations), key=lambda x: x.encode('utf-8'))
    return 'Title: ' + _frame(nfc(title)) + '\nDestinations: ' + ''.join(_frame(x) for x in names) + '\nOperator: ' + _frame(nfc(operator))


def fingerprint(title, destinations, operator):
    return hashlib.sha256(passage_text(title, destinations, operator).encode('utf-8')).hexdigest()


def _clean_text(value, max_length=None):
    if value is None:
        return ''
    normalized = nfc(value)
    cleaned = ' '.join(normalized.split())
    if max_length is not None and len(cleaned) > max_length:
        cleaned = cleaned[:max_length].rstrip()
    return cleaned


def _clean_distinct_preserving_order(values):
    if not values:
        return []
    seen = set()
    result = []
    for value in values:
        cleaned = _clean_text(value)
        if cleaned and cleaned not in seen:
            seen.add(cleaned)
            result.append(cleaned)
    return result


def passage_text_v2(
    title,
    destinations=(),
    operator='',
    category=None,
    destination_summary=None,
    pois=(),
    highlights=None,
    description=None,
):
    clean_title = _clean_text(title)
    clean_category = _clean_text(category)
    clean_summary = _clean_text(destination_summary)
    ordered_destinations = _clean_distinct_preserving_order(destinations)
    effective_destinations = ordered_destinations or ([clean_summary] if clean_summary else [])
    ordered_pois = _clean_distinct_preserving_order(pois)
    clean_highlights = _clean_text(highlights, MAX_HIGHLIGHTS_LENGTH)
    clean_description = _clean_text(description, MAX_DESCRIPTION_LENGTH)
    clean_operator = _clean_text(operator)

    lines = [f'Tour: {clean_title}']
    if clean_category:
        lines.append(f'Loại hình: {clean_category}')
    if effective_destinations:
        lines.append('Điểm đến: ' + ', '.join(effective_destinations))
    if ordered_pois:
        lines.append('Điểm tham quan: ' + ', '.join(ordered_pois))
    if clean_highlights:
        lines.append(f'Điểm nổi bật: {clean_highlights}')
    if clean_description:
        lines.append(f'Mô tả: {clean_description}')
    if clean_operator:
        lines.append(f'Nhà điều hành: {clean_operator}')

    joined = '\n'.join(lines)
    if len(joined) > MAX_EMBEDDING_TEXT_LENGTH:
        joined = joined[:MAX_EMBEDDING_TEXT_LENGTH].rstrip()
    return joined


def fingerprint_v2(
    title,
    destinations=(),
    operator='',
    category=None,
    destination_summary=None,
    pois=(),
    highlights=None,
    description=None,
):
    clean_title = _clean_text(title)
    clean_category = _clean_text(category)
    clean_summary = _clean_text(destination_summary)
    ordered_destinations = _clean_distinct_preserving_order(destinations)
    effective_destinations = ordered_destinations or ([clean_summary] if clean_summary else [])
    ordered_pois = _clean_distinct_preserving_order(pois)
    clean_highlights = _clean_text(highlights, MAX_HIGHLIGHTS_LENGTH)
    clean_description = _clean_text(description, MAX_DESCRIPTION_LENGTH)
    clean_operator = _clean_text(operator)

    canonical_destinations = sorted(effective_destinations, key=lambda x: x.encode('utf-8'))
    canonical_pois = sorted(ordered_pois, key=lambda x: x.encode('utf-8'))
    canonical = (
        'Version:' + _frame(INDEX_CONTRACT_VERSION_V2)
        + '\nTitle:' + _frame(clean_title)
        + '\nCategory:' + _frame(clean_category)
        + '\nDestinations:' + ''.join(_frame(x) for x in canonical_destinations)
        + '\nPois:' + ''.join(_frame(x) for x in canonical_pois)
        + '\nHighlights:' + _frame(clean_highlights)
        + '\nDescription:' + _frame(clean_description)
        + '\nOperator:' + _frame(clean_operator)
    )
    return hashlib.sha256(canonical.encode('utf-8')).hexdigest()


def prefixed(text, kind):
    value = nfc(text).strip()
    if kind not in ('query', 'passage') or not value or len(value) > 4000:
        raise ValueError('Invalid embedding input')
    return f'{kind}: {value}'


def metrics(ranking, relevance):
    relevant = {int(key): value for key, value in relevance.items() if value > 0}
    result = {f'recall@{k}': len(set(ranking[:k]) & relevant.keys()) / len(relevant) if relevant else None for k in (5, 10)}
    result['precision@5'] = len(set(ranking[:5]) & relevant.keys()) / 5
    dcg = sum((2 ** relevant.get(key, 0) - 1) / math.log2(i + 2) for i, key in enumerate(ranking[:10]))
    ideal = sum((2 ** grade - 1) / math.log2(i + 2) for i, grade in enumerate(sorted(relevant.values(), reverse=True)[:10]))
    result['ndcg@10'] = dcg / ideal if ideal else None
    return result

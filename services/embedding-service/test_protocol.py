import math
import unittest

from protocol import (
    fingerprint,
    fingerprint_v2,
    metrics,
    passage_text,
    passage_text_v2,
    prefixed,
)


class ProtocolTests(unittest.TestCase):
    def test_public_content_canonical_and_fresh(self):
        self.assertEqual(passage_text('Tour', ['Huế', 'Đà Nẵng'], 'Op'), passage_text('Tour', ['Đà Nẵng', 'Huế'], 'Op'))
        self.assertNotEqual(fingerprint('Tour', ['Huế'], 'Op'), fingerprint('Changed', ['Huế'], 'Op'))
        self.assertEqual(prefixed(' biển ', 'query'), 'query: biển')
        with self.assertRaises(ValueError):
            prefixed(' ', 'query')
        with self.assertRaises(ValueError):
            prefixed('text', 'wrong')

    def test_cross_runtime_unicode_golden(self):
        self.assertEqual(
            fingerprint('Tour 😀\u2028a\u0301\n', ['😀', '\ue000', 'Đà Nẵng', 'Đà Nẵng'], '<Op>&\t"'),
            'a131db8d80d13dcb3245281124e62e3390b5263a6ebc2eaa4ee2ae406811c6eb',
        )

    def test_v2_natural_language_passage_has_no_byte_framing_and_includes_rich_fields(self):
        text = passage_text_v2(
            title='  Hội An – Đà Nẵng 2N1Đ  ',
            destinations=['Đà Nẵng', 'Hội An', 'Đà Nẵng'],
            operator='Biển Xanh Travel',
            category='Văn hóa & Di sản',
            pois=['Bà Nà Hills', 'Chùa Cầu', 'Phố cổ Hội An'],
            highlights='Ngắm đèn lồng và cáp treo Bà Nà',
            description='Hai ngày khám phá\nphố cổ và ẩm thực địa phương.',
        )
        self.assertIn('Tour: Hội An – Đà Nẵng 2N1Đ', text)
        self.assertIn('Loại hình: Văn hóa & Di sản', text)
        self.assertIn('Điểm đến: Đà Nẵng, Hội An', text)
        self.assertIn('Điểm tham quan: Bà Nà Hills, Chùa Cầu, Phố cổ Hội An', text)
        self.assertIn('Điểm nổi bật: Ngắm đèn lồng và cáp treo Bà Nà', text)
        self.assertIn('Mô tả: Hai ngày khám phá phố cổ và ẩm thực địa phương.', text)
        self.assertIn('Nhà điều hành: Biển Xanh Travel', text)
        self.assertNotIn('10:Hội An', text)

    def test_v2_falls_back_to_destination_summary_and_fingerprint_tracks_edits(self):
        text = passage_text_v2(
            title='Tour tối giản',
            destinations=[],
            operator='Dev Travel',
            destination_summary='Huế',
        )
        self.assertIn('Điểm đến: Huế', text)
        fp1 = fingerprint_v2('Tour', ['Huế', 'Đà Nẵng'], 'Op', pois=['A', 'B'], description='Mô tả 1')
        fp2 = fingerprint_v2('Tour', ['Đà Nẵng', 'Huế'], 'Op', pois=['B', 'A'], description='Mô tả 1')
        fp3 = fingerprint_v2('Tour', ['Đà Nẵng', 'Huế'], 'Op', pois=['B', 'A'], description='Mô tả 2')
        self.assertEqual(fp1, fp2)
        self.assertNotEqual(fp1, fp3)

    def test_v2_cross_runtime_unicode_golden(self):
        self.assertEqual(
            fingerprint_v2(
                title='  Hội An – Đà Nẵng\ta\u0301  ',
                destinations=['Huế', 'Đà Nẵng', 'Huế'],
                operator='Biển Xanh Travel',
                category='Văn hóa & Di sản',
                destination_summary='ignored',
                pois=['Chùa Cầu', 'Bà Nà Hills', 'Chùa Cầu'],
                highlights='Ngắm đèn lồng\nvà cáp treo',
                description='Hai ngày khám phá phố cổ.',
            ),
            'fd76d00a0ee753c8bf248bc6a2e354b3d2d625f8846b39ecc37d338123e267fa',
        )

    def test_metrics_known_answer_and_empty_relevance(self):
        result = metrics([1, 2, 3], {1: 2, 3: 1})
        self.assertEqual(result['recall@5'], 1)
        self.assertEqual(result['precision@5'], 0.4)
        self.assertAlmostEqual(result['ndcg@10'], (3 + 1 / math.log2(4)) / (3 + 1 / math.log2(3)))
        self.assertIsNone(metrics([1], {})['recall@5'])


if __name__ == '__main__':
    unittest.main()

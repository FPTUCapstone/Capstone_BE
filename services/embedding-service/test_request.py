import unittest
from pydantic import ValidationError
from app import BatchRequest, Request


class RequestTests(unittest.TestCase):
    def test_empty_normalized_text_is_validation_error(self):
        with self.assertRaises(ValidationError):
            Request(text='   ', kind='query')

    def test_batch_request_accepts_valid_texts_and_rejects_empty_or_oversized(self):
        batch = BatchRequest(texts=['Tour Đà Nẵng', 'Tour Huế'], kind='passage')
        self.assertEqual(len(batch.texts), 2)
        with self.assertRaises(ValidationError):
            BatchRequest(texts=[], kind='passage')
        with self.assertRaises(ValidationError):
            BatchRequest(texts=['ok', '   '], kind='passage')
        with self.assertRaises(ValidationError):
            BatchRequest(texts=['x'] * 65, kind='passage')


if __name__ == '__main__':
    unittest.main()

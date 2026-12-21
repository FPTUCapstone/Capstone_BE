"""CPU E5 inference. Startup fails closed if pinned weights cannot be loaded."""
from contextlib import asynccontextmanager
import os
import threading
import time
from typing import Literal

from fastapi import FastAPI
import psutil
from pydantic import BaseModel, Field, field_validator
import torch
import torch.nn.functional as F
from transformers import AutoModel, AutoTokenizer
from protocol import DIMENSIONS, MODEL, REVISION, VERSION, prefixed

_max_concurrency = max(1, min(8, int(os.getenv('EMBEDDING_MAX_CONCURRENCY', '2'))))
_torch_threads = max(1, min(8, int(os.getenv('EMBEDDING_TORCH_THREADS', '2'))))
_semaphore = threading.BoundedSemaphore(_max_concurrency)
_tokenizer = None
_model = None


@asynccontextmanager
async def lifespan(app):
    global _tokenizer, _model
    torch.set_num_threads(_torch_threads)
    _tokenizer = AutoTokenizer.from_pretrained(MODEL, revision=REVISION, trust_remote_code=False)
    _model = AutoModel.from_pretrained(
        MODEL,
        revision=REVISION,
        trust_remote_code=False,
        use_safetensors=True,
    ).to('cpu').eval()
    yield


app = FastAPI(lifespan=lifespan, docs_url=None, redoc_url=None)


class Request(BaseModel):
    text: str = Field(min_length=1, max_length=4000)
    kind: Literal['query', 'passage']

    @field_validator('text')
    @classmethod
    def nonempty(cls, value):
        if not value.strip():
            raise ValueError('Text must not be empty after normalization')
        return value


class BatchRequest(BaseModel):
    texts: list[str] = Field(min_length=1, max_length=64)
    kind: Literal['query', 'passage']

    @field_validator('texts')
    @classmethod
    def nonempty_items(cls, values):
        for value in values:
            if not value or not value.strip() or len(value) > 4000:
                raise ValueError('Each text must be non-empty and at most 4000 characters')
        return values


def _encode(texts: list[str], kind: str) -> list[list[float]]:
    inputs = [prefixed(text, kind) for text in texts]
    # Bound concurrent CPU inference to cap peak memory while allowing controlled parallelism.
    with _semaphore, torch.inference_mode():
        batch = _tokenizer(inputs, max_length=512, padding=True, truncation=True, return_tensors='pt')
        hidden = _model(**batch).last_hidden_state
        mask = batch['attention_mask'][..., None].bool()
        pooled = hidden.masked_fill(~mask, 0.0).sum(dim=1) / batch['attention_mask'].sum(dim=1)[..., None]
        vectors = F.normalize(pooled, p=2, dim=1).tolist()
    if len(vectors) != len(texts) or any(len(vector) != DIMENSIONS for vector in vectors):
        raise RuntimeError('Pinned model dimension mismatch')
    return vectors


@app.get('/health')
def health():
    return {
        'ready': _model is not None,
        'modelVersion': VERSION,
        'dimensions': DIMENSIONS,
        'maxConcurrency': _max_concurrency,
    }


@app.get('/diagnostics')
def diagnostics():
    process = psutil.Process()
    times = process.cpu_times()
    return {'rssBytes': process.memory_info().rss, 'cpuSeconds': times.user + times.system}


@app.post('/embed')
def embed(request: Request):
    started = time.perf_counter()
    vector = _encode([request.text], request.kind)[0]
    return {'vector': vector, 'modelVersion': VERSION, 'elapsedMs': (time.perf_counter() - started) * 1000}


@app.post('/embed-batch')
def embed_batch(request: BatchRequest):
    started = time.perf_counter()
    vectors = _encode(request.texts, request.kind)
    return {'vectors': vectors, 'modelVersion': VERSION, 'elapsedMs': (time.perf_counter() - started) * 1000}

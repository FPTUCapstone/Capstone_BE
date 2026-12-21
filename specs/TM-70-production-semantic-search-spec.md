# TM-70 Production Hybrid Semantic Tour Search Specification

Status: **Developer Approved (2026-12-21)**
Scope: `Capstone_BE` (`GET /api/v1/tours`, Outbox + Background Sync Worker, `services/embedding-service`, `docker-compose.yml`)
Baseline branch: `origin/develop` (`bd8241794`)
Feature branch: `feat/tm70-production-semantic-search`

## 1. Confirmed Decisions

1. **Public Endpoint Integration (`GET /api/v1/tours`)**:
   - Hybrid semantic + lexical retrieval runs directly inside `SearchToursQueryHandler` behind the `TourSemanticSearch:Enabled` configuration toggle (default `false` in `appsettings.json`, enabled in `docker-compose.yml`).
   - Exact response contract (`PagedToursResponseDto` / `TourSearchItemDto`) and query parameters are preserved unchanged so Web and Mobile clients automatically benefit without breaking changes.
   - No-keyword browse/filter queries never invoke embedding or vector services.
2. **Infrastructure (`embedding-service` + Qdrant)**:
   - Uses pinned `intfloat/multilingual-e5-small@fd1525a9fd15316a2d503bf26ab031a61d056e98` (384-dim L2-normalized cosine) and Qdrant (`v1.13.4`).
   - Removes lab-only loopback/prefix hardcodes (`TM70_SemanticDev_`, `tm70_poc_`) in production adapters while validating URL scheme, collection naming, vector dimensionality, and finite L2 norm.
   - Adds `embedding` and `qdrant` services into `docker-compose.yml` alongside `api`, `sqlserver`, and `redis`.
   - Adds batched embedding (`POST /embed-batch`) and bounded concurrency semaphore to `services/embedding-service/app.py` while keeping `/embed`, `/health`, `/diagnostics`, and v1 PoC fixtures backward-compatible.
3. **Resilience & Freshness (`SEM-D2`, `SEM-D4`)**:
   - **Graceful fallback**: Any embedding/Qdrant outage, timeout, malformed payload, or version mismatch falls back transparently to authoritative SQL lexical search (HTTP 200), logging only safe structured metadata (never raw user query text).
   - **Transactional Outbox + Periodic Reconciliation**:
     - `commerce.TourSearchIndexOutbox` records pending tour sync work inside the same ACID transaction as `Approve`, `Publish`, `Unpublish`, `ApprovePendingChange`, `Delete`, and `UpdateOperatorProfile` (when `CompanyName` changes).
     - `TourSearchIndexSyncBackgroundService` drains due outbox items with row-level lease locking (`UPDLOCK, READPAST, ROWLOCK`) and exponential backoff retries, plus runs periodic full reconciliation against `TourVisibility.PublicTour(now)` to self-heal scheduled `PublishedAtUtc` transitions, operator account locks, or indirect Category/Destination/POI name edits.
     - Newly published tours not yet embedded remain immediately discoverable via the lexical branch of Hybrid Union.
4. **Expanded Natural-Language Document Content (Contract v2)**:
   - Contract version: `intfloat/multilingual-e5-small@fd1525a9fd15316a2d503bf26ab031a61d056e98:mean-pool-l2-512-v2`.
   - Separates `EmbeddingText` (clean natural Vietnamese/multilingual text, no byte-length framing, comma-separated destinations/POIs, highest-signal fields first, bounded to 1,800 characters for E5's 512-token limit) from `Fingerprint` (deterministic SHA-256 over canonical framed fields).
   - Indexed public fields: `Title`, `Category.Name`, `Destinations` (fallback to `DestinationSummary` when `TourDestinations` is empty), ordered distinct itinerary `POI` names, `Highlights` (capped 400 chars), `Description` (capped 700 chars), and `OperatorName`.
   - Legacy PoC v1 `SemanticTourDocument` / `protocol.py` functions and fixtures remain frozen and untouched.

## 2. Retrieval, Relevance Gating, Ranking, and Scaling

- **No 256-tour cap**: Qdrant uses HNSW top-K (`TopK`, default 100, configurable 20..1000) with `score_threshold = MinCosineScore` (default `0.78`). Collection validation/creation is cached at first use rather than re-fetched on every search request.
- **Single SQL Transaction**: Semantic retrieval executes *before* opening the `SERIALIZABLE` SQL transaction (eliminating double SQL reads and preventing SQL locks during external HTTP calls).
- **SQL-Authoritative Filtering**: Every explicit filter (`TourVisibility.PublicTour`, `destination`, `minPrice`, `maxPrice`, `durationDays`, `category`, `hasDates` with `StartAtUtc >= now`, `minimumRating` via `PublicTourRatingProjection`, `bookableOnly` via `PublicTourBookability`) is enforced by SQL before ranking, counting, and paging. Unpublished/hidden tours can never leak from stale vector points.
- **Relevance Gating (Fixing Irrelevant Queries & Non-Relevance Sorts)**:
  - Among SQL-eligible semantic hits:
    - Hard floor: `score >= MinCosineScore` (default `0.78`).
    - Dynamic top margin: `score >= max(MinCosineScore, topScore - RelativeScoreMargin)` (default `RelativeScoreMargin = 0.06`).
    - Out-of-domain guard: when `lexicalMatches.Count == 0`, require `topScore >= StrongSemanticMinScore` (default `0.835`); otherwise semantic noise is rejected so out-of-domain queries return an empty page (`TotalCount = 0`).
  - Final candidate set = `LexicalMatches ∪ GatedSemanticMatches`.
  - When `sort == relevance`: weighted Reciprocal Rank Fusion:
    $$\text{RRF}(t) = \mathbb{I}_{t \in L}\frac{w_{\text{lex}}}{k + \text{rank}_L(t)} + \mathbb{I}_{t \in S}\frac{w_{\text{sem}}}{k + \text{rank}_S(t)}$$
    with defaults `k = 60`, `w_lex = 1.15`, `w_sem = 1.0`, tie-breaking by `RawAverage DESC (nulls last)`, `Title ASC (Latin1_General_100_CI_AI)`, `TourId ASC`.
  - When `sort` is `priceAsc`, `priceDesc`, `rating`, or `departureDate`: sorts strictly over the candidate union (`LexicalMatches ∪ GatedSemanticMatches`), so `keyword` always scopes the results.

## 3. Acceptance Criteria

- **AC-1**: `TourSemanticDocument` builds clean natural-language `EmbeddingText` (no byte-length framing, includes Category/Destinations-or-Summary/POIs/Highlights/Description/Operator) and deterministic `Fingerprint` changing on any indexed field edit.
- **AC-2**: `SearchToursQueryHandler` with semantic enabled executes hybrid RRF, enforces all SQL filters & `bookableOnly` & `PublicTourRatingProjection`, gates out-of-domain queries to empty, and respects `keyword` under non-relevance sorts (`priceAsc`, `priceDesc`, `rating`, `departureDate`).
- **AC-3**: When embedding/Qdrant fails, times out, or returns invalid vectors, `SearchToursQueryHandler` falls back gracefully to SQL lexical search and returns HTTP 200.
- **AC-4**: Tour lifecycle mutations (`Approve`, `Publish`, `Unpublish`, `ApprovePendingChange`, `Delete`, and `UpdateOperatorProfile` company-name change) atomically enqueue `TourSearchIndexOutboxItem` rows.
- **AC-5**: `TourSearchIndexSyncProcessor` claims outbox batches, deduplicates by `TourId`, batch-embeds and upserts public tours, deletes unpublished/removed tours, retries transient failures with backoff, and reconciles full SQL public corpus vs Qdrant manifest beyond 256 tours.
- **AC-6**: `embedding-service` supports `/embed-batch` and bounded concurrency while all existing v1/v2 Python tests pass unchanged.
- **AC-7**: All existing unit and integration tests pass with zero regression (`TourSemanticSearch:Enabled = false` by default in `appsettings.json` and `TripMateApiFactory`).

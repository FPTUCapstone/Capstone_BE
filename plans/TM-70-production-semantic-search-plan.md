# TM-70 Production Hybrid Semantic Tour Search Implementation Plan

Spec: `specs/TM-70-production-semantic-search-spec.md`

## Task Breakdown (TDD, Atomic Execution)

### Task 1: Database-First Outbox Migration, Domain Entity, EF Configuration & Lifecycle Hooks
- **Files**:
  - `database/migrations/20261221_add_tour_search_index_outbox.sql`
  - `src/TripMate.Domain/Enums/TourSearchIndexSyncStatus.cs`
  - `src/TripMate.Domain/Entities/TourSearchIndexOutboxItem.cs`
  - `src/TripMate.Infrastructure/Persistence/Configurations/TourSearchIndexOutboxItemConfiguration.cs`
  - `src/TripMate.Application/Common/Interfaces/IApplicationDbContext.cs`
  - `src/TripMate.Infrastructure/Persistence/ApplicationDbContext.cs`
  - `src/TripMate.Application/Features/Admin/Tours/Review/TourReviewCommandHandlers.cs`
  - `src/TripMate.Application/Features/Operator/Tours/PendingChanges/Approve/ApprovePendingChangeCommandHandler.cs`
  - `src/TripMate.Application/Features/Operator/Tours/Delete/DeleteOperatorTourCommandHandler.cs`
  - `src/TripMate.Application/Features/Operator/Profile/Update/UpdateOperatorProfileCommandHandler.cs`
  - `tests/TripMate.Application.UnitTests/Tours/TourSearchIndexOutboxTests.cs`
- **Verification**: `dotnet test tests/TripMate.Application.UnitTests --filter "TourSearchIndexOutboxTests|TourReview|ApprovePendingChange|UpdateOperatorProfile"`

### Task 2: Expanded Semantic Document Contract v2 & Embedding Service Upgrades
- **Files**:
  - `src/TripMate.Application/Features/Tours/SemanticSearch/TourSemanticDocument.cs`
  - `src/TripMate.Application/Features/Tours/SemanticSearch/TourSemanticSearchContracts.cs`
  - `services/embedding-service/protocol.py` (keep v1 intact, add `VERSION_V2`, `passage_text_v2`, `fingerprint_v2`)
  - `services/embedding-service/app.py` (add `/embed-batch`, bounded concurrency semaphore)
  - `services/embedding-service/Dockerfile` (non-root user & cache dir)
  - `services/embedding-service/test_protocol.py` & `test_request.py` (add v2 & batch tests)
  - `tests/TripMate.Application.UnitTests/Tours/TourSemanticDocumentTests.cs`
- **Verification**: Python unittest suite (`test_protocol`, `test_comparator`, `test_request`, `test_labels_v2`, `test_rating`) + `dotnet test tests/TripMate.Application.UnitTests --filter "TourSemanticDocumentTests"`

### Task 3: Production Options, Qdrant Vector Store & Embedding HTTP Client
- **Files**:
  - `src/TripMate.Application/Features/Tours/SemanticSearch/TourSemanticSearchOptions.cs`
  - `src/TripMate.Infrastructure/Services/TourSemanticSearch/TourSemanticSearchOptionsValidator.cs`
  - `src/TripMate.Infrastructure/Services/TourSemanticSearch/HttpTourEmbeddingClient.cs`
  - `src/TripMate.Infrastructure/Services/TourSemanticSearch/QdrantTourVectorStore.cs`
  - `src/TripMate.Infrastructure/Services/TourSemanticSearch/ProductionTourSemanticSearchProvider.cs`
  - `tests/TripMate.Infrastructure.UnitTests/Services/TourSemanticSearchAdapterTests.cs`
- **Verification**: `dotnet test tests/TripMate.Infrastructure.UnitTests --filter "TourSemanticSearchAdapterTests|SemanticAdapterTests"`

### Task 4: Outbox Store, Sync Processor, Reconciler & Background Service
- **Files**:
  - `src/TripMate.Infrastructure/Persistence/SqlServerTourSearchIndexOutboxStore.cs`
  - `src/TripMate.Infrastructure/Services/TourSemanticSearch/TourSearchIndexSyncProcessor.cs`
  - `src/TripMate.Infrastructure/Services/TourSemanticSearch/TourSearchIndexSyncBackgroundService.cs`
  - `src/TripMate.Infrastructure/Services/TourSemanticSearch/TourSearchIndexRetryPolicy.cs`
  - `tests/TripMate.Infrastructure.UnitTests/Services/TourSearchIndexSyncProcessorTests.cs`
- **Verification**: `dotnet test tests/TripMate.Infrastructure.UnitTests --filter "TourSearchIndexSyncProcessorTests"`

### Task 5: Hybrid RRF + Relevance Gating + Graceful Fallback in `SearchToursQueryHandler`
- **Files**:
  - `src/TripMate.Application/Features/Tours/SemanticSearch/TourHybridRanking.cs`
  - `src/TripMate.Application/Features/Tours/Search/SearchToursQueryHandler.cs`
  - `tests/TripMate.Application.UnitTests/Tours/SearchToursHybridTests.cs`
- **Verification**: `dotnet test tests/TripMate.Application.UnitTests --filter "SearchToursHybridTests|Tours"`

### Task 6: DI Registration, `appsettings.json`, `TripMateApiFactory`, and `docker-compose.yml`
- **Files**:
  - `src/TripMate.Infrastructure/Services/TourSemanticSearch/TourSemanticSearchServiceCollectionExtensions.cs`
  - `src/TripMate.Infrastructure/DependencyInjection.cs`
  - `src/TripMate.Api/appsettings.json`
  - `src/TripMate.Api/appsettings.Testing.json`
  - `tests/TripMate.Api.IntegrationTests/Infrastructure/TripMateApiFactory.cs`
  - `docker-compose.yml`
  - `tests/TripMate.Api.IntegrationTests/Tours/SearchToursEndpointTests.cs` (add hybrid/fallback endpoint tests)
- **Verification**: `dotnet build`, full Application + Infrastructure unit tests + `SearchToursEndpointTests` + `DevTourHttpTests` + Python tests.

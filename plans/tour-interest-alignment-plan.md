# Tour interest alignment

1. Reproduce the cross-matches with two profiles in
   `RefreshTourRecommendationsCommandHandlerTests.cs` and check both directions
   in `TourRecommendationCandidateReaderTests.cs`. Share the existing catalog
   rules from `TravelerPreferenceCatalog.cs` with `TourRecommendationCandidateReader.cs`
   and `RefreshTourRecommendationsCommandHandler.cs`. Check matching and unrelated
   tours, detailed tags and missing interests. Cover one of two matches in
   `TourRecommendationScoringTests.cs` and use traveler coverage in
   `TourRecommendationScoring.cs`.
2. Test changed, cleared and equivalent interests in
   `GetLatestTourRecommendationsQueryHandlerTests.cs` and separate price and
   interest changes in `TourRecommendationSqlServerTests.cs`. Check normalized
   interests in `GetLatestTourRecommendationsQueryHandler.cs` without additional
   round trips or changes to historical scores.
3. Run `dotnet test TripMate.slnx --filter FullyQualifiedName~TourRecommendation`
   then `dotnet test TripMate.slnx`. Compare with the clean baseline and check
   for unrelated changes.

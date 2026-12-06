/*
    QA-audit TM-71 (finding P1-TM71-1): TourRecommendationScoring.Calculate already computes the
    list of matching reasons (interest tags, destination, date, budget, trip history, pace,
    transport, diet) for every candidate, but commerce.TourRecommendationLogs never had a column
    to persist it — RefreshTourRecommendationsCommandHandler and
    GetLatestTourRecommendationsQueryHandler both hardcoded an empty array for
    TourRecommendationItemDto.MatchingReasons, so the reasons never reached the client.

    matching_reasons stores the reasons as a JSON array of strings (e.g. ["Destination","Budget"]),
    matching the shape TourRecommendationScore.MatchingReasons already produces in memory.

    Non-destructive and idempotent: the ADD COLUMN is guarded by sys.columns. NULL is allowed so
    existing rows (recommended before this migration) read back as an empty list in the
    application layer rather than failing a NOT NULL backfill.
*/
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'commerce.TourRecommendationLogs') AND name = N'matching_reasons')
BEGIN
    ALTER TABLE commerce.TourRecommendationLogs ADD matching_reasons NVARCHAR(MAX) NULL;
END
GO

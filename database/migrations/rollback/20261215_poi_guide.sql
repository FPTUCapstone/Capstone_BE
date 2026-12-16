-- Disable guide reads or roll back the app first. Keep both tables once any history exists.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

DECLARE @hasHistory BIT = 0;
IF OBJECT_ID(N'catalog.PoiGuideRevisions', N'U') IS NOT NULL
BEGIN
    IF EXISTS (SELECT 1 FROM catalog.PoiGuideRevisions WITH (TABLOCKX, HOLDLOCK))
        SET @hasHistory = 1;
END;
IF OBJECT_ID(N'catalog.PoiGuideEvidence', N'U') IS NOT NULL
BEGIN
    IF EXISTS (SELECT 1 FROM catalog.PoiGuideEvidence WITH (TABLOCKX, HOLDLOCK))
        SET @hasHistory = 1;
END;

IF @hasHistory = 0
BEGIN
    DROP TABLE IF EXISTS catalog.PoiGuideEvidence;
    DROP TABLE IF EXISTS catalog.PoiGuideRevisions;
END
ELSE
    PRINT 'POI guide history retained. The previous application can ignore the additive tables.';

COMMIT TRANSACTION;
GO

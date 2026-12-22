-- Rollback of 20261222_poi_opening_breaks.sql. Idempotent. The breaks Staff entered are lost.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'catalog.POIOpeningBreaks', N'U') IS NOT NULL
    DROP TABLE catalog.POIOpeningBreaks;
COMMIT;

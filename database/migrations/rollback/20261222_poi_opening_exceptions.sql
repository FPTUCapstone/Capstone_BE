-- Rollback of 20261222_poi_opening_exceptions.sql. Idempotent. The special days Staff entered are lost.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'catalog.POIOpeningExceptions', N'U') IS NOT NULL
    DROP TABLE catalog.POIOpeningExceptions;
COMMIT;

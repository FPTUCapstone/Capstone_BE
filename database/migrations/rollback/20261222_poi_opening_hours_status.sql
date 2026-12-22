-- Rollback of 20261222_poi_opening_hours_status.sql. Idempotent. The statuses Staff chose are lost.
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;

IF EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE name = N'CK_POIs_OpeningHoursStatus' AND parent_object_id = OBJECT_ID(N'catalog.POIs'))
    ALTER TABLE catalog.POIs DROP CONSTRAINT CK_POIs_OpeningHoursStatus;

IF EXISTS (
    SELECT 1 FROM sys.default_constraints
    WHERE name = N'DF_POIs_OpeningHoursStatus' AND parent_object_id = OBJECT_ID(N'catalog.POIs'))
    ALTER TABLE catalog.POIs DROP CONSTRAINT DF_POIs_OpeningHoursStatus;

IF COL_LENGTH('catalog.POIs', 'opening_hours_status') IS NOT NULL
    ALTER TABLE catalog.POIs DROP COLUMN opening_hours_status;

COMMIT;

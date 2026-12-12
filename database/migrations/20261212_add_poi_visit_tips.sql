/*
POI visit tips: practical advice for visitors (best time to go, parking, tickets, dress code).

visit_tips is optional free text shown on the public POI detail page. Staff and Administrators edit it
through PUT /api/v1/admin/pois/{id}/visit-tips, separate from the full-replace master data update, so
clients that do not know this field never clear it.

Rerunnable: the column is created only when missing. Backward compatible: nullable, no default.
*/
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'catalog.POIs', N'U') IS NULL
    THROW 51000, 'POI visit tips require catalog.POIs.', 1;

IF COL_LENGTH(N'catalog.POIs', N'visit_tips') IS NULL
    ALTER TABLE catalog.POIs ADD visit_tips NVARCHAR(1000) NULL;

COMMIT TRANSACTION;
GO

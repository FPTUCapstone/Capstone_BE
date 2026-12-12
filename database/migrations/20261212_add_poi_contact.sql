/*
POI detail enrichment: public contact details of a point of interest.

phone_number and website_url are optional facts shown on the public POI detail page. Staff and
Administrators edit them through PUT /api/v1/pois/{id}/contact, separate from the full-replace master
data update, so clients that do not know these fields never clear them.

Rerunnable: each column and constraint is created only when missing.
*/
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'catalog.POIs', N'U') IS NULL
    THROW 51000, 'POI contact details require catalog.POIs.', 1;

IF COL_LENGTH(N'catalog.POIs', N'phone_number') IS NULL
    ALTER TABLE catalog.POIs ADD phone_number NVARCHAR(30) NULL;

IF COL_LENGTH(N'catalog.POIs', N'website_url') IS NULL
    ALTER TABLE catalog.POIs ADD website_url NVARCHAR(500) NULL;

COMMIT TRANSACTION;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE parent_object_id = OBJECT_ID(N'catalog.POIs') AND name = N'CK_POIs_WebsiteUrl')
    ALTER TABLE catalog.POIs ADD CONSTRAINT CK_POIs_WebsiteUrl
        CHECK (website_url IS NULL OR website_url LIKE N'http://%' OR website_url LIKE N'https://%');
GO

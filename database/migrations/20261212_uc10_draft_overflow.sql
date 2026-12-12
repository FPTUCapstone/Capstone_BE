/* UC-10 draft overflow: a stay length the Traveler typed (is_stay_custom), a place the system added to fill
   spare time (added_by_fill), and the added places the Traveler removed for one request
   (fill_dismissed_poi_ids_json). Additive, idempotent, and rerunnable: existing rows get 0 / NULL. */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'planning.ItineraryItems', N'U') IS NULL
    THROW 51212, 'planning.ItineraryItems must exist before applying the draft overflow migration.', 1;

IF OBJECT_ID(N'planning.SchedulingRequests', N'U') IS NULL
    THROW 51212, 'planning.SchedulingRequests must exist before applying the draft overflow migration.', 1;

IF COL_LENGTH(N'planning.ItineraryItems', N'is_stay_custom') IS NULL
    ALTER TABLE planning.ItineraryItems ADD is_stay_custom BIT NOT NULL
        CONSTRAINT DF_ItineraryItems_IsStayCustom DEFAULT 0;

IF COL_LENGTH(N'planning.ItineraryItems', N'added_by_fill') IS NULL
    ALTER TABLE planning.ItineraryItems ADD added_by_fill BIT NOT NULL
        CONSTRAINT DF_ItineraryItems_AddedByFill DEFAULT 0;

IF COL_LENGTH(N'planning.SchedulingRequests', N'fill_dismissed_poi_ids_json') IS NULL
    ALTER TABLE planning.SchedulingRequests ADD fill_dismissed_poi_ids_json NVARCHAR(MAX) NULL;

COMMIT TRANSACTION;

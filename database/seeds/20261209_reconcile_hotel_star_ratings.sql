/*
   Reconcile hotel/resort star_rating values in TripMateDB against official Vietnam Tourism /
   hotel classification records (found during 2026-12-09 cross-check):
   - 5069 Anantara Hoi An Resort: 4 -> 5 (official 5-star resort)
   - 5201 Son Hoi An Boutique Hotel & Spa: 5 -> 4 (4-star boutique hotel)
   - 5235 Record Hotel Da Nang: 3 -> 4 (4-star hotel)
   - 5056 Bonsai Villa Hoi An: 2 -> NULL (Villa, non-hotel stay; swap tag to Villa)
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;

IF DB_NAME() <> N'TripMateDB'
    THROW 51000, N'Select TripMateDB before running this reconciliation.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    -- 5069 Anantara Hoi An Resort -> 5 stars
    UPDATE catalog.POIs
    SET star_rating = 5,
        description = REPLACE(ISNULL(description, N''), N'4 sao', N'5 sao'),
        updated_at = SYSUTCDATETIME()
    WHERE poi_id = 5069 AND category_id = 59;

    DELETE FROM catalog.POITagMap WHERE poi_id = 5069 AND tag_id IN (272, 273, 274);
    IF NOT EXISTS (SELECT 1 FROM catalog.POITagMap WHERE poi_id = 5069 AND tag_id = 275)
        INSERT INTO catalog.POITagMap (poi_id, tag_id) VALUES (5069, 275);

    -- 5201 Son Hoi An Boutique Hotel & Spa -> 4 stars
    UPDATE catalog.POIs
    SET star_rating = 4,
        description = REPLACE(ISNULL(description, N''), N'khách sạn 5 sao', N'khách sạn 4 sao'),
        updated_at = SYSUTCDATETIME()
    WHERE poi_id = 5201 AND category_id = 59;

    DELETE FROM catalog.POITagMap WHERE poi_id = 5201 AND tag_id IN (272, 273, 275);
    IF NOT EXISTS (SELECT 1 FROM catalog.POITagMap WHERE poi_id = 5201 AND tag_id = 274)
        INSERT INTO catalog.POITagMap (poi_id, tag_id) VALUES (5201, 274);

    -- 5235 Record Hotel Da Nang -> 4 stars
    UPDATE catalog.POIs
    SET star_rating = 4,
        description = REPLACE(ISNULL(description, N''), N'khách sạn 3 sao', N'khách sạn 4 sao'),
        updated_at = SYSUTCDATETIME()
    WHERE poi_id = 5235 AND category_id = 59;

    DELETE FROM catalog.POITagMap WHERE poi_id = 5235 AND tag_id IN (272, 273, 275);
    IF NOT EXISTS (SELECT 1 FROM catalog.POITagMap WHERE poi_id = 5235 AND tag_id = 274)
        INSERT INTO catalog.POITagMap (poi_id, tag_id) VALUES (5235, 274);

    -- 5056 Bonsai Villa Hoi An -> NULL (Villa)
    UPDATE catalog.POIs
    SET star_rating = NULL,
        updated_at = SYSUTCDATETIME()
    WHERE poi_id = 5056 AND category_id = 59;

    DELETE FROM catalog.POITagMap WHERE poi_id = 5056 AND tag_id IN (272, 273, 274, 275);
    DECLARE @VillaTagId INT = (SELECT TOP (1) tag_id FROM catalog.Tags WHERE name = N'Villa');
    IF @VillaTagId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM catalog.POITagMap WHERE poi_id = 5056 AND tag_id = @VillaTagId)
        INSERT INTO catalog.POITagMap (poi_id, tag_id) VALUES (5056, @VillaTagId);

    COMMIT TRANSACTION;

    SELECT poi_id, name, star_rating FROM catalog.POIs WHERE poi_id IN (5056, 5069, 5201, 5235) ORDER BY poi_id;
    SELECT ISNULL(CAST(star_rating AS VARCHAR(10)), 'NULL') AS StarRating, COUNT(*) AS Cnt
    FROM catalog.POIs WHERE category_id = 59 AND status = 'Active'
    GROUP BY star_rating ORDER BY star_rating DESC;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

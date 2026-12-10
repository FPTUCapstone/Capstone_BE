/*
   Add nullable star_rating (1..5) column to catalog.POIs for hotel/stay star classification
   and ensure Vietnamese star-rating tags exist in catalog.Tags.
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;

IF DB_NAME() <> N'TripMateDB'
    THROW 51000, N'Select TripMateDB before running this migration.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    IF COL_LENGTH(N'catalog.POIs', N'star_rating') IS NULL
    BEGIN
        ALTER TABLE catalog.POIs
            ADD star_rating TINYINT NULL
                CONSTRAINT CK_POIs_StarRating CHECK (star_rating IS NULL OR star_rating BETWEEN 1 AND 5);
    END;

    INSERT INTO catalog.Tags (name)
    SELECT v.name
    FROM (VALUES
        (N'Khách sạn 2 sao'),
        (N'Khách sạn 3 sao'),
        (N'Khách sạn 4 sao'),
        (N'Khách sạn 5 sao')
    ) AS v(name)
    WHERE NOT EXISTS (SELECT 1 FROM catalog.Tags t WHERE t.name = v.name);

    COMMIT TRANSACTION;
    SELECT COL_LENGTH(N'catalog.POIs', N'star_rating') AS StarRatingColLen;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

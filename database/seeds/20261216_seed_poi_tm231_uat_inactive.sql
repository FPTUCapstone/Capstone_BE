/*
   Hide the three TM-231 payment UAT places from travelers.

   "[TM231 UAT] ..." places (hotel, restaurant, vehicle rental) were created to accept provider payments on the
   live system and still show to real users. Setting the place Inactive also removes their services and stay listing
   from the public catalogue, which lists only Active places. Nothing else changes: services, stay listing, provider
   links and past bookings are kept.

   Matched by id AND name. Idempotent: a place already Inactive is left alone.
   @DryRun = 1 (default) prints what would change and rolls back. Set it to 0 to apply.
   Undo: the script prints a ready UPDATE statement that restores status = 'Active' and the previous updated_at.
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @DryRun BIT = 1;

BEGIN TRY
    BEGIN TRANSACTION;

    CREATE TABLE #Targets
    (
        poi_id BIGINT NOT NULL PRIMARY KEY,
        name NVARCHAR(400) COLLATE Latin1_General_100_CI_AI NOT NULL
    );

    INSERT INTO #Targets (poi_id, name)
    VALUES
        (5709, N'[TM231 UAT] Khách sạn thử nghiệm'),
        (5710, N'[TM231 UAT] Nhà hàng thử nghiệm'),
        (5711, N'[TM231 UAT] Cho thuê xe thử nghiệm');

    SELECT p.poi_id, p.name, p.status, p.updated_at
    INTO #Matched
    FROM #Targets AS t
    INNER JOIN catalog.POIs AS p ON p.poi_id = t.poi_id AND p.name COLLATE Latin1_General_100_CI_AI = t.name;

    -- What stays attached to the places, by booking status.
    SELECT m.poi_id, b.status AS booking_status, COUNT(*) AS bookings
    FROM #Matched AS m
    INNER JOIN commercial.Services AS s ON s.poi_id = m.poi_id
    INNER JOIN commercial.ServiceBookings AS b ON b.service_id = s.service_id
    GROUP BY m.poi_id, b.status
    ORDER BY m.poi_id, b.status;

    SELECT poi_id, updated_at INTO #ToChange FROM #Matched WHERE status = N'Active';

    UPDATE p
    SET p.status = N'Inactive', p.updated_at = SYSUTCDATETIME()
    FROM catalog.POIs AS p
    INNER JOIN #ToChange AS c ON c.poi_id = p.poi_id;

    DECLARE @Changed INT = @@ROWCOUNT;

    DECLARE @Matched INT = (SELECT COUNT(*) FROM #Matched);
    DECLARE @Already INT = (SELECT COUNT(*) FROM #Matched WHERE status = N'Inactive');
    PRINT CONCAT(N'Requested: 3; matched by id and name: ', @Matched, N'; set Inactive: ', @Changed,
                 N'; already Inactive: ', @Already);

    IF @Changed > 0
    BEGIN
        DECLARE @UndoRows NVARCHAR(MAX) =
            (SELECT STRING_AGG(CAST(CONCAT(N'(', poi_id, N', ''', CONVERT(NVARCHAR(33), updated_at, 126), N''')') AS NVARCHAR(MAX)), N',')
             FROM #ToChange);
        PRINT CONCAT(N'Undo: UPDATE p SET p.status = N''Active'', p.updated_at = v.updated_at FROM catalog.POIs AS p INNER JOIN (VALUES ',
                     @UndoRows, N') AS v(poi_id, updated_at) ON v.poi_id = p.poi_id WHERE p.status = N''Inactive'';');
    END

    IF @DryRun = 1
    BEGIN
        ROLLBACK TRANSACTION;
        PRINT N'Dry run: rolling back. Set @DryRun = 0 to apply.';
    END
    ELSE
    BEGIN
        COMMIT TRANSACTION;
        PRINT N'Applied.';
    END
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

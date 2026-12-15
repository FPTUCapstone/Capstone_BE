/*
   UC-10 phase 2 (A3): sets a realistic visit duration for 57 places that still have the default 60 minutes
   (avg_visit_duration_minutes), as reviewed by the project owner on 2026-12-15 (A3_visit_duration_review.csv,
   column approved_minutes). Large beaches 90; Ba Na / big sites 90-180; short photo stops 20-30; a few others by hand.
   A place the owner left blank in the review is not in this file and keeps its 60 minutes.

   Fill-only: a place is changed only while its duration is still exactly 60. A place whose duration was already
   edited (any other value) is left alone and reported. A place is matched by poi_id AND name (accent-insensitive).
   Idempotent: a second run finds no place at 60 minutes among the targets that differs from the approved value.

   Values are in the range 15-600 and multiples of 5, like the minutes a traveler can type per stop. The planner
   rounds and clamps its own scaled minutes the same way (VisitDurationPolicy).

   @DryRun = 1 (default) prints the before/after table and rolls back. Set it to 0 to apply.
   Undo: the script prints a ready UPDATE statement that puts 60 back on the changed places.
*/
SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @DryRun BIT = 1;

BEGIN TRY
    BEGIN TRANSACTION;

    CREATE TABLE #Targets
    (
        poi_id BIGINT NOT NULL PRIMARY KEY,
        name NVARCHAR(400) COLLATE Latin1_General_100_CI_AI NOT NULL,
        approved_minutes INT NOT NULL CHECK (approved_minutes BETWEEN 15 AND 600 AND approved_minutes % 5 = 0)
    );

    INSERT INTO #Targets (poi_id, name, approved_minutes)
    VALUES
        (3231, N'Bãi biển Kim Liên', 90),
        (336, N'Bãi biển Mỹ Khê', 90),
        (2721, N'Bãi biển Nguyễn Tất Thành', 90),
        (345, N'Bãi biển Non Nước', 90),
        (4202, N'Bãi biển Sơn Trà', 90),
        (2994, N'Bãi Biển T20', 90),
        (4742, N'Bãi Biển Thiên Đường', 90),
        (3282, N'Bãi biển Tiên Sa', 90),
        (4095, N'Bãi biển Xuân Hà Beach', 90),
        (3990, N'Bãi biển Xuân Thiên', 90),
        (3023, N'Bãi Cát Vàng', 90),
        (3691, N'Bãi Cát Vàng Nam King', 90),
        (4716, N'Bãi đá lặn ngắm san hô', 90),
        (2972, N'Bãi Phi Lao', 90),
        (2953, N'Bãi tắm Hoàng Sa', 90),
        (4123, N'Bãi tắm Liên Chiểu', 90),
        (3153, N'Bãi tắm Mân Thái', 90),
        (3300, N'Bãi Tắm Nam Ô', 90),
        (4128, N'Bãi tắm Nam Xuân Thiều', 90),
        (3885, N'Bãi tắm Ngã 3 Nguyễn An Ninh - Nguyễn Tất Thành', 90),
        (4278, N'Bãi tắm Nguyễn Thần Hiến', 90),
        (3686, N'Bãi tắm Phạm Văn Đồng', 90),
        (4315, N'Bãi tắm Sơn Thủy', 90),
        (3404, N'Bãi Tắm Tân Trà', 90),
        (2832, N'Bãi Tắm Yên Khê', 90),
        (4656, N'Bãi Trường Ngọc', 90),
        (4452, N'Bãi Yên Ngựa', 90),
        (3791, N'Biển Thanh Bình', 90),
        (5359, N'Bảo Tàng Tỉnh Quảng Nam', 90),
        (4887, N'Công viên Đất nung Thanh Hà', 90),
        (337, N'Cầu Vàng', 30),
        (338, N'Chùa Linh Ứng Sơn Trà', 80),
        (3103, N'Tháp Xá Lợi', 30),
        (3184, N'Tượng Phật Quan Âm - Chùa Mỹ Khê', 30),
        (350, N'Du thuyền sông Hàn', 75),
        (5360, N'Đình Thạch Tân địa đạo Kỳ Anh, Quảng Nam', 90),
        (5399, N'Phật viện Đồng Dương', 90),
        (5361, N'TƯỢNG ĐÀI MẸ THỨ', 30),
        (2755, N'Chợ Đêm An Thượng', 90),
        (4302, N'Chợ đêm Helio - B. Night Market', 90),
        (339, N'Chợ Hàn', 45),
        (4549, N'Phố đi bộ - chợ đêm Bạch Đằng Đà Nẵng', 90),
        (341, N'Đèo Hải Vân', 90),
        (4160, N'Núi Sơn Trà', 120),
        (3716, N'Công viên 29/3', 45),
        (349, N'Công viên Biển Đông', 30),
        (4309, N'Bana Hill Muslim prayer room', 20),
        (3588, N'Journey to the West Figure Statues', 30),
        (4906, N'Khu dự trữ sinh quyển thế giới Cù Lao Chàm', 180),
        (3315, N'Lầu Chuông', 30),
        (4853, N'Linh Phong Bảo Tháp', 30),
        (3978, N'Mosque / musholla / Muslim prayer room', 20),
        (4881, N'Old Town Sunset View Point', 30),
        (4408, N'Tượng Phật Di Lặc', 30),
        (4121, N'Tượng Phật Nhập Niết Bàn', 30),
        (3329, N'Tượng Phật Thích Ca Mâu Ni', 30),
        (4126, N'Tượng Quan Thế Âm Bồ Tát', 30);

    DECLARE @Requested INT = (SELECT COUNT(*) FROM #Targets);
    DECLARE @Matched INT =
        (SELECT COUNT(*) FROM #Targets AS t
         INNER JOIN catalog.POIs AS p ON p.poi_id = t.poi_id AND p.name COLLATE Latin1_General_100_CI_AI = t.name);
    DECLARE @Mismatch NVARCHAR(MAX) =
        (SELECT STRING_AGG(CAST(t.poi_id AS NVARCHAR(MAX)), N', ')
         FROM #Targets AS t
         WHERE NOT EXISTS (SELECT 1 FROM catalog.POIs AS p
                           WHERE p.poi_id = t.poi_id AND p.name COLLATE Latin1_General_100_CI_AI = t.name));
    DECLARE @Edited NVARCHAR(MAX) =
        (SELECT STRING_AGG(CONCAT(p.poi_id, N' (', p.avg_visit_duration_minutes, N')'), N', ')
         FROM #Targets AS t
         INNER JOIN catalog.POIs AS p ON p.poi_id = t.poi_id AND p.name COLLATE Latin1_General_100_CI_AI = t.name
         WHERE p.avg_visit_duration_minutes <> 60 AND p.avg_visit_duration_minutes <> t.approved_minutes);

    -- Before/after table: only the places that will change (also the undo list, old value is always 60).
    SELECT p.poi_id, p.name, p.avg_visit_duration_minutes AS old_minutes, t.approved_minutes AS new_minutes
    INTO #Changes
    FROM #Targets AS t
    INNER JOIN catalog.POIs AS p ON p.poi_id = t.poi_id AND p.name COLLATE Latin1_General_100_CI_AI = t.name
    WHERE p.avg_visit_duration_minutes = 60 AND t.approved_minutes <> 60;

    UPDATE p
    SET avg_visit_duration_minutes = c.new_minutes, updated_at = SYSUTCDATETIME()
    FROM catalog.POIs AS p
    INNER JOIN #Changes AS c ON c.poi_id = p.poi_id
    WHERE p.avg_visit_duration_minutes = 60;
    DECLARE @Changed INT = @@ROWCOUNT;

    PRINT CONCAT(N'Requested: ', @Requested, N'; matched by id and name: ', @Matched, N'; duration changed: ', @Changed);
    IF @Mismatch IS NOT NULL PRINT CONCAT(N'Skipped (id missing or name differs): ', @Mismatch);
    IF @Edited IS NOT NULL PRINT CONCAT(N'Left alone (duration already edited, id and current minutes): ', @Edited);
    SELECT poi_id, name, old_minutes, new_minutes FROM #Changes ORDER BY poi_id;
    IF @Changed > 0
    BEGIN
        DECLARE @UndoIds NVARCHAR(MAX) = (SELECT STRING_AGG(CAST(poi_id AS NVARCHAR(MAX)), N',') FROM #Changes);
        PRINT CONCAT(N'Undo: UPDATE catalog.POIs SET avg_visit_duration_minutes = 60, updated_at = SYSUTCDATETIME() WHERE poi_id IN (', @UndoIds, N');');
    END

    DROP TABLE #Changes;
    DROP TABLE #Targets;

    IF @DryRun = 1
    BEGIN
        PRINT N'Dry run: rolling back. Set @DryRun = 0 to apply.';
        ROLLBACK TRANSACTION;
    END
    ELSE
        COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

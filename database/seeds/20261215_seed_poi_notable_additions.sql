/*
   UC-10 phase 2 (B3): adds the "Nổi bật" tag to 26 well-known Da Nang and Hoi An places the catalog did not
   tag (Ba Na Hills, Cau Vang, Ngu Hanh Son, Dragon Bridge, Cham Museum, My Khe beach, Han Market, Hoi An old town ...),
   chosen by the project owner on 2026-12-15 (B3_notable_additions_proposal.csv, add_notable = Y; My Son (365) was left out
   because it is outside Da Nang and Hoi An). All 26 are places the planner can pick.
   With 20261215_seed_poi_notable_removals.sql applied first, 19 + 26 = 45 planner-selectable places carry the
   tag (about 5.2% of 861), under the AC-B3.1 limit of 10%. The script prints the measured share at the end.

   Only the tag link (catalog.POITagMap) is added; the tag is created only if it does not exist. A place is matched by
   poi_id AND name (accent-insensitive); a place that already has the tag is left alone. Idempotent.

   @DryRun = 1 (default) prints what would change and rolls back. Set it to 0 to apply.
   Undo: the script prints the added ids and a ready DELETE statement.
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
        (7, N'Khu du lịch Bà Nà'),
        (337, N'Cầu Vàng'),
        (5, N'Núi Thủy Sơn - Ngũ Hành Sơn'),
        (338, N'Chùa Linh Ứng Sơn Trà'),
        (13, N'Cầu Rồng'),
        (4078, N'Cầu Sông Hàn'),
        (1, N'Bảo tàng Điêu khắc Chăm Đà Nẵng'),
        (336, N'Bãi biển Mỹ Khê'),
        (339, N'Chợ Hàn'),
        (3166, N'Bán đảo Sơn Trà'),
        (355, N'Phố cổ Hội An'),
        (356, N'Chùa Cầu'),
        (357, N'Hội quán Phúc Kiến'),
        (358, N'Nhà cổ Tấn Ký'),
        (359, N'Rừng dừa Bảy Mẫu'),
        (366, N'Cù Lao Chàm'),
        (341, N'Đèo Hải Vân'),
        (2, N'Bảo tàng Đà Nẵng'),
        (343, N'Cầu Tình Yêu'),
        (8, N'Công viên suối khoáng nóng Núi Thần Tài'),
        (360, N'Làng gốm Thanh Hà'),
        (363, N'Làng rau Trà Quế'),
        (361, N'Bãi biển An Bàng'),
        (344, N'Nhà thờ Chính Tòa Đà Nẵng'),
        (340, N'Chợ Cồn'),
        (364, N'Chợ Hội An');

    DECLARE @TagId INT = (SELECT tag_id FROM catalog.Tags WHERE name = N'Nổi bật');
    IF @TagId IS NULL
    BEGIN
        INSERT INTO catalog.Tags (name) VALUES (N'Nổi bật');
        SET @TagId = SCOPE_IDENTITY();
        PRINT N'Tag "Nổi bật" did not exist and was created.';
    END

    DECLARE @Requested INT = (SELECT COUNT(*) FROM #Targets);
    DECLARE @Matched INT =
        (SELECT COUNT(*) FROM #Targets AS t
         INNER JOIN catalog.POIs AS p ON p.poi_id = t.poi_id AND p.name COLLATE Latin1_General_100_CI_AI = t.name);
    DECLARE @Mismatch NVARCHAR(MAX) =
        (SELECT STRING_AGG(CAST(t.poi_id AS NVARCHAR(MAX)), N', ')
         FROM #Targets AS t
         WHERE NOT EXISTS (SELECT 1 FROM catalog.POIs AS p
                           WHERE p.poi_id = t.poi_id AND p.name COLLATE Latin1_General_100_CI_AI = t.name));

    SELECT p.poi_id, p.name
    INTO #Added
    FROM #Targets AS t
    INNER JOIN catalog.POIs AS p ON p.poi_id = t.poi_id AND p.name COLLATE Latin1_General_100_CI_AI = t.name
    WHERE NOT EXISTS (SELECT 1 FROM catalog.POITagMap AS m WHERE m.poi_id = p.poi_id AND m.tag_id = @TagId);

    INSERT INTO catalog.POITagMap (poi_id, tag_id)
    SELECT poi_id, @TagId FROM #Added;
    DECLARE @AddedRows INT = @@ROWCOUNT;

    PRINT CONCAT(N'Requested: ', @Requested, N'; matched by id and name: ', @Matched, N'; tag added to: ', @AddedRows,
                 N'; already tagged: ', @Matched - @AddedRows);
    IF @Mismatch IS NOT NULL PRINT CONCAT(N'Skipped (id missing or name differs): ', @Mismatch);
    IF @AddedRows > 0
    BEGIN
        SELECT poi_id, name AS added_to FROM #Added ORDER BY poi_id;
        DECLARE @UndoIds NVARCHAR(MAX) = (SELECT STRING_AGG(CAST(poi_id AS NVARCHAR(MAX)), N',') FROM #Added);
        PRINT CONCAT(N'Undo: DELETE FROM catalog.POITagMap WHERE tag_id = ', @TagId, N' AND poi_id IN (', @UndoIds, N');');
    END

    -- AC-B3.1: tagged places among the ones the planner can pick (PlanningPoiEligibility), on the state after this run.
    ;WITH Selectable AS
    (
        SELECT p.poi_id
        FROM catalog.POIs AS p
        JOIN catalog.POICategories AS c ON c.category_id = p.category_id
        WHERE p.status = 'Active'
          AND p.source_url IS NOT NULL
          AND p.verified_at IS NOT NULL
          AND EXISTS (SELECT 1 FROM catalog.POIOpeningHours AS h
                      WHERE h.poi_id = p.poi_id AND h.is_closed = 0 AND h.open_time IS NOT NULL AND h.close_time IS NOT NULL)
          AND c.name COLLATE Latin1_General_100_CI_AI NOT IN
              (N'Food and Drink', N'FoodAndDrink', N'Ẩm thực', N'Ăn uống', N'Restaurant', N'Nhà hàng', N'Quán ăn', N'Café', N'Cafe', N'Coffee',
               N'Hotel', N'Khách sạn', N'Lưu trú', N'Accommodation', N'Resort', N'Homestay')
          AND NOT EXISTS (SELECT 1 FROM commercial.Services AS s WHERE s.poi_id = p.poi_id AND s.service_category = 'Hotel')
    )
    SELECT (SELECT COUNT(*) FROM Selectable) AS planner_selectable,
           (SELECT COUNT(*) FROM Selectable AS s
             WHERE EXISTS (SELECT 1 FROM catalog.POITagMap AS m WHERE m.poi_id = s.poi_id AND m.tag_id = @TagId)) AS notable_and_selectable,
           CAST(100.0 * (SELECT COUNT(*) FROM Selectable AS s
                          WHERE EXISTS (SELECT 1 FROM catalog.POITagMap AS m WHERE m.poi_id = s.poi_id AND m.tag_id = @TagId))
                 / NULLIF((SELECT COUNT(*) FROM Selectable), 0) AS DECIMAL(5, 2)) AS notable_share_percent_after_this_run;

    DROP TABLE #Added;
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

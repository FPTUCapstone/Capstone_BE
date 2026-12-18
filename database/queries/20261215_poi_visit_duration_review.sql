-- UC-10 phase 2 (A3): review list of places whose visit length is still the 60-minute default.
-- READ ONLY: one SELECT, nothing is changed. Export the result to CSV for the team to review OUTSIDE the repository.
-- suggested_minutes is only a starting proposal by category (the table below); the team decides each row. A row
-- with an empty suggestion has no proposal on purpose. Nothing here is applied: the seed (database/seeds) takes a
-- reviewed id -> minutes list.
SET NOCOUNT ON;
DECLARE @Proposal TABLE (category NVARCHAR(100) COLLATE Latin1_General_100_CI_AI PRIMARY KEY, minutes INT NOT NULL);
INSERT @Proposal (category, minutes) VALUES
    (N'Bảo tàng', 90), (N'Danh lam & Di sản', 90), (N'Lịch sử', 75), (N'Văn hóa', 75), (N'Kiến trúc', 45),
    (N'Bãi biển', 90), (N'Công viên nước', 180), (N'Giải trí', 90), (N'Thiên nhiên', 90),
    (N'Điểm tham quan thiên nhiên', 90), (N'Mua sắm', 60), (N'Giáo dục', 60), (N'Thư giãn', 60);
;WITH Selectable AS
(
    -- A place the planner may pick on its own (PlanningPoiEligibility): Active, a source and a verification date,
    -- at least one open day, and not food and drink or accommodation (category alias or a Hotel service).
    SELECT p.poi_id, p.name, p.city, p.avg_visit_duration_minutes, c.name AS category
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
SELECT s.poi_id,
       s.name,
       s.category,
       s.city,
       s.avg_visit_duration_minutes AS current_minutes,
       pr.minutes AS suggested_minutes,
       (SELECT STRING_AGG(t.name, N', ') WITHIN GROUP (ORDER BY t.name)
          FROM catalog.POITagMap AS m JOIN catalog.Tags AS t ON t.tag_id = m.tag_id
         WHERE m.poi_id = s.poi_id) AS tags
FROM Selectable AS s
LEFT JOIN @Proposal AS pr ON pr.category = s.category COLLATE Latin1_General_100_CI_AI
WHERE s.avg_visit_duration_minutes = 60
ORDER BY s.category, s.name;

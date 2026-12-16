-- UC-10 phase 2 (B3): review list of the places tagged "Nổi bật" and their share of what the planner can pick.
-- READ ONLY. Result set 1 is the summary (the target of AC-B3.1 is a share below 10%), result set 2 the list for the
-- team to review OUTSIDE the repository. Nothing is changed.
SET NOCOUNT ON;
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
SELECT (SELECT COUNT(*) FROM catalog.POITagMap AS m JOIN catalog.Tags AS t ON t.tag_id = m.tag_id WHERE t.name = N'Nổi bật') AS tagged_places,
       (SELECT COUNT(*) FROM Selectable) AS planner_selectable,
       (SELECT COUNT(*) FROM Selectable AS s
         WHERE EXISTS (SELECT 1 FROM catalog.POITagMap AS m JOIN catalog.Tags AS t ON t.tag_id = m.tag_id
                       WHERE m.poi_id = s.poi_id AND t.name = N'Nổi bật')) AS notable_and_selectable,
       CAST(100.0 * (SELECT COUNT(*) FROM Selectable AS s
                      WHERE EXISTS (SELECT 1 FROM catalog.POITagMap AS m JOIN catalog.Tags AS t ON t.tag_id = m.tag_id
                                    WHERE m.poi_id = s.poi_id AND t.name = N'Nổi bật'))
             / NULLIF((SELECT COUNT(*) FROM Selectable), 0) AS DECIMAL(5, 2)) AS notable_share_percent;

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
SELECT p.poi_id,
       p.name,
       c.name AS category,
       p.city,
       p.avg_visit_duration_minutes AS minutes,
       CASE WHEN EXISTS (SELECT 1 FROM Selectable AS s WHERE s.poi_id = p.poi_id) THEN 1 ELSE 0 END AS planner_selectable,
       p.tripadvisor_location_id,
       (SELECT STRING_AGG(t2.name, N', ') WITHIN GROUP (ORDER BY t2.name)
          FROM catalog.POITagMap AS m2 JOIN catalog.Tags AS t2 ON t2.tag_id = m2.tag_id
         WHERE m2.poi_id = p.poi_id) AS tags
FROM catalog.POIs AS p
JOIN catalog.POICategories AS c ON c.category_id = p.category_id
WHERE EXISTS (SELECT 1 FROM catalog.POITagMap AS m JOIN catalog.Tags AS t ON t.tag_id = m.tag_id
              WHERE m.poi_id = p.poi_id AND t.name = N'Nổi bật')
ORDER BY planner_selectable DESC, c.name, p.name;

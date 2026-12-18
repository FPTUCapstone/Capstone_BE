-- UC-10 phase 2 (A4): how often travelers type their own minutes, per place. A place that is often typed to
-- the same different number is a candidate for a better catalog duration. READ ONLY, nothing is changed.
-- Only visits of itineraries are counted; the reviewer decides, no number is applied from here.
SET NOCOUNT ON;
SELECT p.poi_id,
       p.name,
       c.name AS category,
       p.avg_visit_duration_minutes AS catalog_minutes,
       COUNT(*) AS custom_stays,
       MIN(i.stay_duration_minutes) AS min_typed,
       MAX(i.stay_duration_minutes) AS max_typed,
       CAST(AVG(CAST(i.stay_duration_minutes AS FLOAT)) AS DECIMAL(8, 1)) AS mean_typed,
       -- median of the typed minutes for the place
       MAX(med.median_typed) AS median_typed
FROM planning.ItineraryItems AS i
JOIN catalog.POIs AS p ON p.poi_id = i.poi_id
JOIN catalog.POICategories AS c ON c.category_id = p.category_id
CROSS APPLY (SELECT TOP (1) PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY i2.stay_duration_minutes) OVER () AS median_typed
               FROM planning.ItineraryItems AS i2
              WHERE i2.poi_id = i.poi_id AND i2.is_stay_custom = 1 AND i2.item_kind = 'Visit') AS med
WHERE i.is_stay_custom = 1 AND i.item_kind = 'Visit' AND i.poi_id IS NOT NULL
GROUP BY p.poi_id, p.name, c.name, p.avg_visit_duration_minutes
ORDER BY custom_stays DESC, p.name;

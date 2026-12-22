-- Rolls back 20261222_poi_search_aliases_qa2112.sql: removes the aliases it set, only where they are still exactly its values.
-- The airport's verified_at is not cleared: it is the same fact as a staff verification, and clearing it would hide the
-- airport from the place search again. Clear it by hand (UPDATE catalog.POIs SET verified_at = NULL WHERE poi_id = 5088) if needed.
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;
IF COL_LENGTH('catalog.POIs', 'search_aliases') IS NOT NULL
    EXEC(N'
UPDATE catalog.POIs SET search_aliases = NULL
WHERE poi_id = 1
  AND search_aliases = N''Bảo tàng Chăm|Bảo tàng Điêu khắc Chăm|Cham Museum|Museum of Cham Sculpture'';
UPDATE catalog.POIs SET search_aliases = NULL
WHERE poi_id = 5088
  AND search_aliases = N''Sân bay Quốc tế Đà Nẵng|Sân bay Đà Nẵng|Sân bay DAD|Da Nang International Airport|Danang Airport'';
');
COMMIT;

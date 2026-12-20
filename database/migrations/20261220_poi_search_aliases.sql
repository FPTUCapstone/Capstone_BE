-- QA 2026-12-19 F05: other names travellers type (brand, old name). Values are separated by '|'.
-- Idempotent. Seeds are matched on id and name, so databases without these places are not touched,
-- and a value that is already set is kept.
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;

IF COL_LENGTH('catalog.POIs', 'search_aliases') IS NULL
    ALTER TABLE catalog.POIs ADD search_aliases NVARCHAR(500) NULL;

-- Dynamic SQL: the column does not exist when this batch is compiled.
EXEC(N'
UPDATE catalog.POIs
SET search_aliases = N''Sun World|Sun World Bà Nà Hills|Bà Nà Hills|Cầu Vàng|Golden Bridge''
WHERE poi_id = 7 AND name = N''Khu du lịch Bà Nà'' AND search_aliases IS NULL;

UPDATE catalog.POIs
SET search_aliases = N''Chùa Linh Ứng – Ngũ Hành Sơn|Ngũ Hành Sơn|Marble Mountains''
WHERE poi_id = 5 AND name = N''Núi Thủy Sơn - Ngũ Hành Sơn'' AND search_aliases IS NULL;

UPDATE catalog.POIs
SET search_aliases = N''Vinpearl Land|Vinpearl Land Nam Hội An|Vinperland''
WHERE poi_id = 4882 AND name = N''VinWonders Nam Hội An'' AND search_aliases IS NULL;
');

COMMIT;

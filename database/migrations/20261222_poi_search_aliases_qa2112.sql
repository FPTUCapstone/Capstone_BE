-- QA 2026-12-21 QA-08: other names travellers type for two places, and the airport's verification.
--   * poi 1 "Bảo tàng Điêu khắc Chăm Đà Nẵng": typed as "Bảo tàng Chăm".
--   * poi 5088 "Cảng hàng không quốc tế Đà Nẵng": typed as "Sân bay Quốc tế Đà Nẵng". It also has no verified_at, and the
--     place search only returns verified places, so without it no alias can make the airport appear (the owner decided on
--     2026-12-22 to verify this one place only; the other unverified places are not touched).
-- Values are separated by '|'. Idempotent. A place is matched on id AND name, so a database without these places is not
-- touched, and an alias or a verification date that is already set is kept. Poi 342 (Asia Park) is deliberately left
-- Inactive and without an alias (owner decision 2026-12-22).
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;

-- Dynamic SQL: the alias column is added by 20261220_poi_search_aliases.sql, which may not be compiled in yet.
IF COL_LENGTH('catalog.POIs', 'search_aliases') IS NOT NULL
    EXEC(N'
UPDATE catalog.POIs
SET search_aliases = N''Bảo tàng Chăm|Bảo tàng Điêu khắc Chăm|Cham Museum|Museum of Cham Sculpture''
WHERE poi_id = 1
  AND name = N''Bảo tàng Điêu khắc Chăm Đà Nẵng'' COLLATE Latin1_General_100_CI_AI
  AND search_aliases IS NULL;
PRINT CONCAT(N''Cham museum alias set on '', @@ROWCOUNT, N'' place(s).'');

UPDATE catalog.POIs
SET search_aliases = N''Sân bay Quốc tế Đà Nẵng|Sân bay Đà Nẵng|Sân bay DAD|Da Nang International Airport|Danang Airport''
WHERE poi_id = 5088
  AND name = N''Cảng hàng không quốc tế Đà Nẵng'' COLLATE Latin1_General_100_CI_AI
  AND search_aliases IS NULL;
PRINT CONCAT(N''Airport alias set on '', @@ROWCOUNT, N'' place(s).'');
');

UPDATE catalog.POIs
SET verified_at = SYSUTCDATETIME(), updated_at = SYSUTCDATETIME()
WHERE poi_id = 5088
  AND name = N'Cảng hàng không quốc tế Đà Nẵng' COLLATE Latin1_General_100_CI_AI
  AND verified_at IS NULL;
PRINT CONCAT(N'Airport verified_at set on ', @@ROWCOUNT, N' place(s).');

COMMIT;

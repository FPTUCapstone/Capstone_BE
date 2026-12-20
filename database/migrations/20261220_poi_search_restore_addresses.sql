-- F01 put search words into two addresses until the search could read other names (search_aliases).
-- Run only after that search is deployed. Idempotent: only the temporary text is replaced.
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;

UPDATE catalog.POIs SET address = N'Thôn An Sơn, Hòa Vang, Đà Nẵng', updated_at = SYSUTCDATETIME()
WHERE poi_id = 7 AND address = N'Sun World Bà Nà Hills - Cầu Vàng (Golden Bridge), Thôn An Sơn, Hòa Vang, Đà Nẵng';

UPDATE catalog.POIs SET address = N'Đường Huyền Trân Công Chúa, Ngũ Hành Sơn, Đà Nẵng', updated_at = SYSUTCDATETIME()
WHERE poi_id = 5 AND address = N'Chùa Linh Ứng – Ngũ Hành Sơn, đường Huyền Trân Công Chúa, Ngũ Hành Sơn, Đà Nẵng';

COMMIT;

-- Put the temporary search words back, for a rollback of the app to the search without other names.
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;

UPDATE catalog.POIs SET address = N'Sun World Bà Nà Hills - Cầu Vàng (Golden Bridge), Thôn An Sơn, Hòa Vang, Đà Nẵng', updated_at = SYSUTCDATETIME()
WHERE poi_id = 7 AND address = N'Thôn An Sơn, Hòa Vang, Đà Nẵng';

UPDATE catalog.POIs SET address = N'Chùa Linh Ứng – Ngũ Hành Sơn, đường Huyền Trân Công Chúa, Ngũ Hành Sơn, Đà Nẵng', updated_at = SYSUTCDATETIME()
WHERE poi_id = 5 AND address = N'Đường Huyền Trân Công Chúa, Ngũ Hành Sơn, Đà Nẵng';

COMMIT;

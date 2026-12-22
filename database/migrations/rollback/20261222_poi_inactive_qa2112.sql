-- Rolls back 20261222_poi_inactive_qa2112.sql: sets the four places Active again. The migration prints the exact undo
-- statement (with each place's previous updated_at) when it runs; this is the plain version.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
UPDATE catalog.POIs SET status = N'Active', updated_at = SYSUTCDATETIME()
WHERE poi_id IN (2956, 3436, 5503, 2691) AND status = N'Inactive';
COMMIT;

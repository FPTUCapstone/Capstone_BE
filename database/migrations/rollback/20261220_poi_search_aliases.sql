-- Roll the app back first: the search reads this column.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('catalog.POIs', 'search_aliases') IS NOT NULL
    ALTER TABLE catalog.POIs DROP COLUMN search_aliases;
COMMIT;

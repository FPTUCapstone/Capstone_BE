-- Rollback for 20261222_seed_tour_market_price_references.sql
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID(N'commerce.TourMarketPriceReferences', N'U') IS NOT NULL
BEGIN
    DELETE FROM commerce.TourMarketPriceReferences
    WHERE created_by IS NULL
      AND observed_at_utc = '2026-12-22T09:00:00';
END;
GO

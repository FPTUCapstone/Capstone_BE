-- Rollback for 20261222_add_tour_market_price_references.sql
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID(N'commerce.TourMarketPriceReferences', N'U') IS NOT NULL
BEGIN
    DROP TABLE commerce.TourMarketPriceReferences;
END;
GO

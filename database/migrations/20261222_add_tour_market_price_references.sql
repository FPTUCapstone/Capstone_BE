-- Tour external market price comparison: verified prices from other tour sellers
-- (Klook, Traveloka, iVIVU, GetYourGuide, Vietravel, Saigontourist, etc.).
-- Idempotent migration safe for repeated execution via database/apply-schema.sh.

SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID(N'commerce.TourMarketPriceReferences', N'U') IS NULL
BEGIN
    CREATE TABLE commerce.TourMarketPriceReferences (
        reference_id BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_TourMarketPriceReferences PRIMARY KEY,
        tour_id BIGINT NOT NULL
            CONSTRAINT FK_TourMarketPriceReferences_Tour FOREIGN KEY
            REFERENCES commerce.Tours(tour_id) ON DELETE CASCADE,
        source_name NVARCHAR(80) NOT NULL,
        external_tour_title NVARCHAR(250) NOT NULL,
        external_url NVARCHAR(1000) NOT NULL,
        price_vnd DECIMAL(12,2) NOT NULL,
        duration_days INT NOT NULL
            CONSTRAINT DF_TourMarketPriceReferences_DurationDays DEFAULT 1,
        inclusions_summary NVARCHAR(500) NULL,
        notes NVARCHAR(500) NULL,
        observed_at_utc DATETIME2 NOT NULL,
        is_active BIT NOT NULL
            CONSTRAINT DF_TourMarketPriceReferences_IsActive DEFAULT 1,
        created_by BIGINT NULL
            CONSTRAINT FK_TourMarketPriceReferences_CreatedBy FOREIGN KEY
            REFERENCES dbo.Users(user_id),
        updated_by BIGINT NULL
            CONSTRAINT FK_TourMarketPriceReferences_UpdatedBy FOREIGN KEY
            REFERENCES dbo.Users(user_id),
        created_at DATETIME2 NOT NULL
            CONSTRAINT DF_TourMarketPriceReferences_CreatedAt DEFAULT SYSUTCDATETIME(),
        updated_at DATETIME2 NOT NULL
            CONSTRAINT DF_TourMarketPriceReferences_UpdatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT CK_TourMarketPriceReferences_PriceVnd CHECK (price_vnd > 0),
        CONSTRAINT CK_TourMarketPriceReferences_DurationDays CHECK (duration_days BETWEEN 1 AND 60),
        CONSTRAINT CK_TourMarketPriceReferences_SourceName CHECK (LEN(LTRIM(RTRIM(source_name))) > 0),
        CONSTRAINT CK_TourMarketPriceReferences_ExternalTourTitle CHECK (LEN(LTRIM(RTRIM(external_tour_title))) > 0),
        CONSTRAINT CK_TourMarketPriceReferences_ExternalUrl CHECK (
            external_url LIKE N'https://%' OR external_url LIKE N'http://%')
    );
END;
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'commerce.TourMarketPriceReferences')
      AND name = N'IX_TourMarketPriceReferences_Tour_Active'
)
BEGIN
    CREATE INDEX IX_TourMarketPriceReferences_Tour_Active
        ON commerce.TourMarketPriceReferences(tour_id, is_active, price_vnd, reference_id);
END;
GO

IF COL_LENGTH('commercial.ServiceBookings','fulfilment_json') IS NULL
    ALTER TABLE commercial.ServiceBookings ADD fulfilment_json nvarchar(max) NULL;
IF COL_LENGTH('commercial.ServiceBookings','needs_review') IS NULL
    ALTER TABLE commercial.ServiceBookings ADD needs_review bit NOT NULL CONSTRAINT DF_ServiceBookings_review DEFAULT 0;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('commercial.ServiceBookings') AND name='IX_ServiceBookings_review')
    CREATE INDEX IX_ServiceBookings_review ON commercial.ServiceBookings(service_booking_id) WHERE needs_review=1;

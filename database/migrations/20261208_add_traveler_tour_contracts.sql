SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'commerce.TourContractVersions', N'U') IS NULL
    BEGIN
        CREATE TABLE commerce.TourContractVersions (
            contract_version_id BIGINT IDENTITY(1,1) NOT NULL
                CONSTRAINT PK_TourContractVersions PRIMARY KEY,
            tour_id BIGINT NOT NULL
                CONSTRAINT FK_TourContractVersions_Tour REFERENCES commerce.Tours(tour_id),
            uploaded_by BIGINT NOT NULL
                CONSTRAINT FK_TourContractVersions_Uploader REFERENCES dbo.Users(user_id),
            file_name NVARCHAR(255) NOT NULL,
            storage_key NVARCHAR(400) NOT NULL,
            sha256 CHAR(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
            uploaded_at DATETIME2 NOT NULL,
            CONSTRAINT CK_TourContractVersions_Sha256 CHECK
                (LEN(sha256) = 64 AND sha256 NOT LIKE '%[^0-9A-Fa-f]%')
        );

        CREATE INDEX IX_TourContractVersions_TourVersion
            ON commerce.TourContractVersions(tour_id, contract_version_id DESC);
    END;

    IF OBJECT_ID(N'commerce.BookingContractAcceptances', N'U') IS NULL
    BEGIN
        CREATE TABLE commerce.BookingContractAcceptances (
            booking_id BIGINT NOT NULL
                CONSTRAINT PK_BookingContractAcceptances PRIMARY KEY
                CONSTRAINT FK_BookingContractAcceptances_Booking REFERENCES commerce.Bookings(booking_id),
            contract_version_id BIGINT NOT NULL
                CONSTRAINT FK_BookingContractAcceptances_Version REFERENCES commerce.TourContractVersions(contract_version_id),
            accepted_by BIGINT NOT NULL
                CONSTRAINT FK_BookingContractAcceptances_Traveler REFERENCES dbo.Users(user_id),
            accepted_at DATETIME2 NOT NULL,
            accepted_booking_details NVARCHAR(MAX) NOT NULL,
            CONSTRAINT CK_BookingContractAcceptances_Details CHECK (ISJSON(accepted_booking_details) = 1)
        );

        CREATE INDEX IX_BookingContractAcceptances_Version
            ON commerce.BookingContractAcceptances(contract_version_id);
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

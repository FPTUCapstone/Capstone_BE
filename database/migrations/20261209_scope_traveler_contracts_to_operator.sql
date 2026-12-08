SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;
    IF COL_LENGTH('commerce.TourContractVersions', 'tour_operator_user_id') IS NULL
    BEGIN
        ALTER TABLE commerce.TourContractVersions ALTER COLUMN tour_id BIGINT NULL;
        ALTER TABLE commerce.TourContractVersions ADD tour_operator_user_id BIGINT NULL
            CONSTRAINT FK_TourContractVersions_Operator REFERENCES dbo.Users(user_id);
        EXEC(N'CREATE INDEX IX_TourContractVersions_OperatorVersion
            ON commerce.TourContractVersions(tour_operator_user_id, contract_version_id DESC)');
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

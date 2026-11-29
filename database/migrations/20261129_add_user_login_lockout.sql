/* UC-04 / SRS BR-11 (DF-009): temporary password sign-in lockout after 5 consecutive failures. */
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.Users', N'failed_login_attempts') IS NULL
    ALTER TABLE dbo.Users ADD failed_login_attempts INT NOT NULL
        CONSTRAINT DF_Users_FailedLoginAttempts DEFAULT 0 WITH VALUES;

IF COL_LENGTH(N'dbo.Users', N'lockout_end_utc') IS NULL
    ALTER TABLE dbo.Users ADD lockout_end_utc DATETIME2 NULL;

COMMIT TRANSACTION;

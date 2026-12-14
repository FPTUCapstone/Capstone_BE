-- Adds nullable avatar_url columns to social.TravelGroups and social.ChatGroups
-- so travel groups and independent chat groups can store custom group avatars.

IF COL_LENGTH(N'social.TravelGroups', N'avatar_url') IS NULL
BEGIN
    ALTER TABLE social.TravelGroups
        ADD avatar_url NVARCHAR(500) NULL;
END;
GO

IF COL_LENGTH(N'social.ChatGroups', N'avatar_url') IS NULL
BEGIN
    ALTER TABLE social.ChatGroups
        ADD avatar_url NVARCHAR(500) NULL;
END;
GO

/*
    UC-35 / F2-TC10: structured transport modes for tour travel-time feasibility warnings.
    Idempotent SQL Server migration.
    - commerce.Tours.transport_mode: nullable tour-level default transport mode
      ('Walking', 'Motorbike', 'Car', 'PublicTransit'). NULL means unspecified (never fabricated).
    - commerce.TourItineraryItems.transport_mode_to_next: nullable per-leg override for A -> B.
    - commerce.TourPendingChangeSets.transport_mode: mirrors commerce.Tours.transport_mode when
      the UC-36 pending change table is present.
*/
SET XACT_ABORT ON;
GO

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'commerce.Tours', N'U') IS NULL
        THROW 51000, 'UC-35 requires commerce.Tours.', 1;

    IF COL_LENGTH(N'commerce.Tours', N'transport_mode') IS NULL
        EXEC sys.sp_executesql N'ALTER TABLE commerce.Tours ADD transport_mode VARCHAR(20) NULL;';

    IF NOT EXISTS (
        SELECT 1
        FROM sys.columns AS column_info
        INNER JOIN sys.types AS type_info ON type_info.user_type_id = column_info.user_type_id
        WHERE column_info.object_id = OBJECT_ID(N'commerce.Tours')
          AND column_info.name = N'transport_mode'
          AND type_info.name = N'varchar'
          AND column_info.max_length = 20
          AND column_info.is_nullable = 1)
        THROW 51000, 'commerce.Tours.transport_mode has an incompatible column shape.', 1;

    IF NOT EXISTS (
        SELECT 1 FROM sys.check_constraints
        WHERE name = N'CK_Tours_TransportMode'
          AND parent_object_id = OBJECT_ID(N'commerce.Tours'))
    BEGIN
        EXEC sys.sp_executesql N'
            ALTER TABLE commerce.Tours WITH CHECK
            ADD CONSTRAINT CK_Tours_TransportMode CHECK (
                transport_mode IS NULL
                OR transport_mode IN (''Walking'', ''Motorbike'', ''Car'', ''PublicTransit''));';
    END;

    ALTER TABLE commerce.Tours WITH CHECK
        CHECK CONSTRAINT CK_Tours_TransportMode;

    IF OBJECT_ID(N'commerce.TourItineraryItems', N'U') IS NOT NULL
    BEGIN
        IF COL_LENGTH(N'commerce.TourItineraryItems', N'transport_mode_to_next') IS NULL
            EXEC sys.sp_executesql N'ALTER TABLE commerce.TourItineraryItems ADD transport_mode_to_next VARCHAR(20) NULL;';

        IF NOT EXISTS (
            SELECT 1
            FROM sys.columns AS column_info
            INNER JOIN sys.types AS type_info ON type_info.user_type_id = column_info.user_type_id
            WHERE column_info.object_id = OBJECT_ID(N'commerce.TourItineraryItems')
              AND column_info.name = N'transport_mode_to_next'
              AND type_info.name = N'varchar'
              AND column_info.max_length = 20
              AND column_info.is_nullable = 1)
            THROW 51000, 'commerce.TourItineraryItems.transport_mode_to_next has an incompatible column shape.', 1;

        IF NOT EXISTS (
            SELECT 1 FROM sys.check_constraints
            WHERE name = N'CK_TourItineraryItems_TransportModeToNext'
              AND parent_object_id = OBJECT_ID(N'commerce.TourItineraryItems'))
        BEGIN
            EXEC sys.sp_executesql N'
                ALTER TABLE commerce.TourItineraryItems WITH CHECK
                ADD CONSTRAINT CK_TourItineraryItems_TransportModeToNext CHECK (
                    transport_mode_to_next IS NULL
                    OR transport_mode_to_next IN (''Walking'', ''Motorbike'', ''Car'', ''PublicTransit''));';
        END;

        ALTER TABLE commerce.TourItineraryItems WITH CHECK
            CHECK CONSTRAINT CK_TourItineraryItems_TransportModeToNext;
    END;

    IF OBJECT_ID(N'commerce.TourPendingChangeSets', N'U') IS NOT NULL
    BEGIN
        IF COL_LENGTH(N'commerce.TourPendingChangeSets', N'transport_mode') IS NULL
            EXEC sys.sp_executesql N'ALTER TABLE commerce.TourPendingChangeSets ADD transport_mode VARCHAR(20) NULL;';

        IF NOT EXISTS (
            SELECT 1 FROM sys.check_constraints
            WHERE name = N'CK_TourPendingChangeSets_TransportMode'
              AND parent_object_id = OBJECT_ID(N'commerce.TourPendingChangeSets'))
        BEGIN
            EXEC sys.sp_executesql N'
                ALTER TABLE commerce.TourPendingChangeSets WITH CHECK
                ADD CONSTRAINT CK_TourPendingChangeSets_TransportMode CHECK (
                    transport_mode IS NULL
                    OR transport_mode IN (''Walking'', ''Motorbike'', ''Car'', ''PublicTransit''));';
        END;

        ALTER TABLE commerce.TourPendingChangeSets WITH CHECK
            CHECK CONSTRAINT CK_TourPendingChangeSets_TransportMode;
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

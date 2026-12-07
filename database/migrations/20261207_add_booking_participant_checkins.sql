SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'commerce.BookingParticipants', N'U') IS NULL
    THROW 51400, N'commerce.BookingParticipants must exist before applying the participant check-in migration.', 1;
IF OBJECT_ID(N'commerce.Bookings', N'U') IS NULL
    THROW 51401, N'commerce.Bookings must exist before applying the participant check-in migration.', 1;
IF OBJECT_ID(N'commerce.Tickets', N'U') IS NULL
    THROW 51402, N'commerce.Tickets must exist before applying the participant check-in migration.', 1;
IF OBJECT_ID(N'dbo.Users', N'U') IS NULL
    THROW 51403, N'dbo.Users must exist before applying the participant check-in migration.', 1;

IF OBJECT_ID(N'commerce.BookingParticipantCheckIns', N'U') IS NULL
BEGIN
    CREATE TABLE commerce.BookingParticipantCheckIns
    (
        id                      BIGINT IDENTITY(1,1) NOT NULL,
        booking_participant_id  BIGINT NOT NULL,
        booking_id              BIGINT NOT NULL,
        ticket_id               BIGINT NOT NULL,
        checked_in_by_user_id   BIGINT NOT NULL,
        checked_in_at_utc       DATETIME2 NOT NULL,
        CONSTRAINT PK_BookingParticipantCheckIns PRIMARY KEY (id),
        CONSTRAINT UX_BookingParticipantCheckIns_OnePerParticipant UNIQUE (booking_participant_id),
        CONSTRAINT FK_BookingParticipantCheckIns_BookingParticipants
            FOREIGN KEY (booking_participant_id) REFERENCES commerce.BookingParticipants(participant_id),
        CONSTRAINT FK_BookingParticipantCheckIns_Bookings
            FOREIGN KEY (booking_id) REFERENCES commerce.Bookings(booking_id),
        CONSTRAINT FK_BookingParticipantCheckIns_Tickets
            FOREIGN KEY (ticket_id) REFERENCES commerce.Tickets(ticket_id),
        CONSTRAINT FK_BookingParticipantCheckIns_Users
            FOREIGN KEY (checked_in_by_user_id) REFERENCES dbo.Users(user_id)
    );

    CREATE INDEX IX_BookingParticipantCheckIns_BookingId
        ON commerce.BookingParticipantCheckIns (booking_id);
END;

COMMIT TRANSACTION;

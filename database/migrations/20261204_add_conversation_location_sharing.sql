-- Conversation-scoped live location sharing sessions & immutable chat share cards
-- Supports travel_group, chat_group, and direct conversations without ID collisions.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lockResult int;
EXEC @lockResult = sys.sp_getapplock @Resource = N'TripMate.ConversationLocationSharing.Schema',
    @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 30000;
IF @lockResult < 0 THROW 51000, 'Cannot acquire conversation location sharing schema lock.', 1;
IF SCHEMA_ID(N'social') IS NULL EXEC(N'CREATE SCHEMA social');

IF OBJECT_ID(N'social.ConversationLocationSessions', N'U') IS NULL
BEGIN
    CREATE TABLE social.ConversationLocationSessions (
        session_id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ConversationLocationSessions PRIMARY KEY,
        conversation_kind varchar(12) NOT NULL,
        conversation_id bigint NOT NULL,
        user_id bigint NOT NULL CONSTRAINT FK_ConversationLocationSessions_User REFERENCES dbo.Users(user_id),
        enabled bit NOT NULL,
        updated_at datetime2(7) NOT NULL,
        latitude decimal(9,6) NULL,
        longitude decimal(9,6) NULL,
        recorded_at datetime2(7) NULL,
        CONSTRAINT CK_ConversationLocationSessions_Ids CHECK (conversation_id > 0 AND user_id > 0),
        CONSTRAINT CK_ConversationLocationSessions_Kind CHECK (conversation_kind COLLATE Latin1_General_100_BIN2 IN ('travel_group','chat_group','direct')),
        CONSTRAINT CK_ConversationLocationSessions_Coords CHECK (
            (latitude IS NULL AND longitude IS NULL AND recorded_at IS NULL)
            OR (latitude BETWEEN -90 AND 90 AND longitude BETWEEN -180 AND 180 AND recorded_at IS NOT NULL)
        )
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'social.ConversationLocationSessions') AND name = N'UX_ConversationLocationSessions_ThreadUser')
    CREATE UNIQUE INDEX UX_ConversationLocationSessions_ThreadUser
        ON social.ConversationLocationSessions(conversation_kind, conversation_id, user_id);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'social.ConversationLocationSessions') AND name = N'IX_ConversationLocationSessions_UserEnabled')
    CREATE INDEX IX_ConversationLocationSessions_UserEnabled
        ON social.ConversationLocationSessions(user_id, enabled) INCLUDE (conversation_kind, conversation_id);

IF OBJECT_ID(N'social.LocationShares', N'U') IS NULL
BEGIN
    CREATE TABLE social.LocationShares (
        share_id uniqueidentifier NOT NULL CONSTRAINT PK_LocationShares PRIMARY KEY,
        actor_id bigint NOT NULL,
        client_request_id uniqueidentifier NOT NULL,
        conversation_kind varchar(12) NOT NULL,
        conversation_id bigint NOT NULL,
        message_id bigint NOT NULL,
        sender_name nvarchar(200) NOT NULL,
        latitude decimal(9,6) NOT NULL,
        longitude decimal(9,6) NOT NULL,
        shared_at datetime2(7) NOT NULL,
        CONSTRAINT CK_LocationShares_Ids CHECK (actor_id > 0 AND conversation_id > 0 AND message_id > 0),
        CONSTRAINT CK_LocationShares_Kind CHECK (conversation_kind COLLATE Latin1_General_100_BIN2 IN ('travel_group','chat_group','direct')),
        CONSTRAINT CK_LocationShares_Guids CHECK (share_id <> '00000000-0000-0000-0000-000000000000' AND client_request_id <> '00000000-0000-0000-0000-000000000000'),
        CONSTRAINT CK_LocationShares_Coords CHECK (latitude BETWEEN -90 AND 90 AND longitude BETWEEN -180 AND 180),
        CONSTRAINT CK_LocationShares_SenderName CHECK (LEN(LTRIM(RTRIM(sender_name))) > 0)
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'social.LocationShares') AND name = N'UX_LocationShares_ActorClientRequest')
    CREATE UNIQUE INDEX UX_LocationShares_ActorClientRequest
        ON social.LocationShares(actor_id, client_request_id);

COMMIT;
GO

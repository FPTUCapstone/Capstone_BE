/* Forward migration: add composite nonclustered indexes supporting deterministic
   offset and keyset pagination queries across high-growth operational tables.
   Idempotent and safe to re-run under apply-schema.sh / apply-azure.sh. */
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

-- 1. dbo.AuditLogs: GetAuditLogsQueryHandler orders by (created_at DESC, audit_log_id DESC)
IF OBJECT_ID(N'dbo.AuditLogs', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.AuditLogs', N'created_at') IS NOT NULL
   AND COL_LENGTH(N'dbo.AuditLogs', N'audit_log_id') IS NOT NULL
   AND COL_LENGTH(N'dbo.AuditLogs', N'affected_entity_id') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1 FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'dbo.AuditLogs')
         AND name = N'IX_AuditLogs_CreatedAt'
   )
BEGIN
    EXEC sys.sp_executesql N'
        CREATE NONCLUSTERED INDEX IX_AuditLogs_CreatedAt
            ON dbo.AuditLogs (created_at DESC, audit_log_id DESC)
            INCLUDE (actor_user_id, action_type, affected_entity, affected_entity_id);';
END;
GO

-- 2. commerce.Bookings: GetPlatformBookingsQueryHandler orders by (booked_at DESC, booking_id DESC)
IF OBJECT_ID(N'commerce.Bookings', N'U') IS NOT NULL
   AND COL_LENGTH(N'commerce.Bookings', N'booked_at') IS NOT NULL
   AND COL_LENGTH(N'commerce.Bookings', N'booking_id') IS NOT NULL
   AND COL_LENGTH(N'commerce.Bookings', N'payment_status') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1 FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'commerce.Bookings')
         AND name = N'IX_Bookings_BookedAt'
   )
BEGIN
    EXEC sys.sp_executesql N'
        CREATE NONCLUSTERED INDEX IX_Bookings_BookedAt
            ON commerce.Bookings (booked_at DESC, booking_id DESC)
            INCLUDE (status, payment_status, traveler_user_id, tour_schedule_id);';
END;
GO

-- 3. social.GroupMessages: GetGroupMessagesQueryHandler uses keyset (group_id, message_id DESC)
IF OBJECT_ID(N'social.GroupMessages', N'U') IS NOT NULL
   AND COL_LENGTH(N'social.GroupMessages', N'group_id') IS NOT NULL
   AND COL_LENGTH(N'social.GroupMessages', N'message_id') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1 FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'social.GroupMessages')
         AND name = N'IX_GroupMessages_History'
   )
BEGIN
    EXEC sys.sp_executesql N'
        CREATE NONCLUSTERED INDEX IX_GroupMessages_History
            ON social.GroupMessages (group_id, message_id DESC)
            INCLUDE (sender_user_id, message_type, created_at);';
END;
GO

-- 4. dbo.Notifications: GetNotificationInboxQueryHandler uses keyset (user_id, channel, notification_id DESC)
IF OBJECT_ID(N'dbo.Notifications', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Notifications', N'user_id') IS NOT NULL
   AND COL_LENGTH(N'dbo.Notifications', N'channel') IS NOT NULL
   AND COL_LENGTH(N'dbo.Notifications', N'notification_id') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1 FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'dbo.Notifications')
         AND name = N'IX_Notifications_Inbox'
   )
BEGIN
    EXEC sys.sp_executesql N'
        CREATE NONCLUSTERED INDEX IX_Notifications_Inbox
            ON dbo.Notifications (user_id, channel, notification_id DESC)
            INCLUDE (status, type, created_at);';
END;
GO

-- 5. payment.PayoutSettlement: GetPayoutSettlementsQueryHandler orders by (run_date DESC, id ASC)
IF OBJECT_ID(N'payment.PayoutSettlement', N'U') IS NOT NULL
   AND COL_LENGTH(N'payment.PayoutSettlement', N'run_date') IS NOT NULL
   AND COL_LENGTH(N'payment.PayoutSettlement', N'id') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1 FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'payment.PayoutSettlement')
         AND name = N'IX_PayoutSettlement_RunDate'
   )
BEGIN
    EXEC sys.sp_executesql N'
        CREATE NONCLUSTERED INDEX IX_PayoutSettlement_RunDate
            ON payment.PayoutSettlement (run_date DESC, id ASC)
            INCLUDE (status, tour_operator_user_id, booking_id, batch_id, kind, payout_amount);';
END;
GO

-- 6. dbo.Users: ListUserAccountsQueryHandler filters by role and orders by (created_at DESC, user_id DESC)
IF OBJECT_ID(N'dbo.Users', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.Users', N'role') IS NOT NULL
   AND COL_LENGTH(N'dbo.Users', N'created_at') IS NOT NULL
   AND COL_LENGTH(N'dbo.Users', N'last_login_at') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1 FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'dbo.Users')
         AND name = N'IX_Users_Role_CreatedAt'
   )
BEGIN
    EXEC sys.sp_executesql N'
        CREATE NONCLUSTERED INDEX IX_Users_Role_CreatedAt
            ON dbo.Users (role, created_at DESC, user_id DESC)
            INCLUDE (status, full_name, email, last_login_at);';
END;
GO

-- 7. commerce.PostTripComplaints: Staff/Operator complaint queues order by (submitted_at DESC, complaint_id DESC)
IF OBJECT_ID(N'commerce.PostTripComplaints', N'U') IS NOT NULL
   AND COL_LENGTH(N'commerce.PostTripComplaints', N'status') IS NOT NULL
   AND COL_LENGTH(N'commerce.PostTripComplaints', N'submitted_at') IS NOT NULL
   AND COL_LENGTH(N'commerce.PostTripComplaints', N'complaint_id') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1 FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'commerce.PostTripComplaints')
         AND name = N'IX_PostTripComplaints_Status_SubmittedAt'
   )
BEGIN
    EXEC sys.sp_executesql N'
        CREATE NONCLUSTERED INDEX IX_PostTripComplaints_Status_SubmittedAt
            ON commerce.PostTripComplaints (status, submitted_at DESC, complaint_id DESC)
            INCLUDE (booking_id, traveler_user_id);';
END;
GO

-- 8. commerce.Vouchers: Operator coupon list filters by owner_operator_user_id and orders by (updated_at DESC, voucher_id DESC)
IF OBJECT_ID(N'commerce.Vouchers', N'U') IS NOT NULL
   AND COL_LENGTH(N'commerce.Vouchers', N'owner_operator_user_id') IS NOT NULL
   AND COL_LENGTH(N'commerce.Vouchers', N'updated_at') IS NOT NULL
   AND COL_LENGTH(N'commerce.Vouchers', N'name') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1 FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'commerce.Vouchers')
         AND name = N'IX_Vouchers_Operator_UpdatedAt'
   )
BEGIN
    EXEC sys.sp_executesql N'
        CREATE NONCLUSTERED INDEX IX_Vouchers_Operator_UpdatedAt
            ON commerce.Vouchers (owner_operator_user_id, updated_at DESC, voucher_id DESC)
            INCLUDE (status, valid_from, valid_to, code, name);';
END;
GO

-- 9. commerce.Tours: ListOperatorToursQueryHandler filters by operator_user_id and orders by (updated_at DESC, tour_id DESC)
IF OBJECT_ID(N'commerce.Tours', N'U') IS NOT NULL
   AND COL_LENGTH(N'commerce.Tours', N'operator_user_id') IS NOT NULL
   AND COL_LENGTH(N'commerce.Tours', N'updated_at') IS NOT NULL
   AND COL_LENGTH(N'commerce.Tours', N'published_at') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1 FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'commerce.Tours')
         AND name = N'IX_Tours_Operator_UpdatedAt'
   )
BEGIN
    EXEC sys.sp_executesql N'
        CREATE NONCLUSTERED INDEX IX_Tours_Operator_UpdatedAt
            ON commerce.Tours (operator_user_id, updated_at DESC, tour_id DESC)
            INCLUDE (status, published_at, title, base_price, duration_days);';
END;
GO

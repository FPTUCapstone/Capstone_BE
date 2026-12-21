/* Rollback script for 20261221_add_pagination_composite_indexes.sql */
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'commerce.Tours', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'commerce.Tours') AND name = N'IX_Tours_Operator_UpdatedAt')
    DROP INDEX IX_Tours_Operator_UpdatedAt ON commerce.Tours;
GO

IF OBJECT_ID(N'commerce.Vouchers', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'commerce.Vouchers') AND name = N'IX_Vouchers_Operator_UpdatedAt')
    DROP INDEX IX_Vouchers_Operator_UpdatedAt ON commerce.Vouchers;
GO

IF OBJECT_ID(N'commerce.PostTripComplaints', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'commerce.PostTripComplaints') AND name = N'IX_PostTripComplaints_Status_SubmittedAt')
    DROP INDEX IX_PostTripComplaints_Status_SubmittedAt ON commerce.PostTripComplaints;
GO

IF OBJECT_ID(N'dbo.Users', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Users') AND name = N'IX_Users_Role_CreatedAt')
    DROP INDEX IX_Users_Role_CreatedAt ON dbo.Users;
GO

IF OBJECT_ID(N'payment.PayoutSettlement', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'payment.PayoutSettlement') AND name = N'IX_PayoutSettlement_RunDate')
    DROP INDEX IX_PayoutSettlement_RunDate ON payment.PayoutSettlement;
GO

IF OBJECT_ID(N'dbo.Notifications', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Notifications') AND name = N'IX_Notifications_Inbox')
    DROP INDEX IX_Notifications_Inbox ON dbo.Notifications;
GO

IF OBJECT_ID(N'social.GroupMessages', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'social.GroupMessages') AND name = N'IX_GroupMessages_History')
    DROP INDEX IX_GroupMessages_History ON social.GroupMessages;
GO

IF OBJECT_ID(N'commerce.Bookings', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'commerce.Bookings') AND name = N'IX_Bookings_BookedAt')
    DROP INDEX IX_Bookings_BookedAt ON commerce.Bookings;
GO

IF OBJECT_ID(N'dbo.AuditLogs', N'U') IS NOT NULL
   AND EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.AuditLogs') AND name = N'IX_AuditLogs_CreatedAt')
    DROP INDEX IX_AuditLogs_CreatedAt ON dbo.AuditLogs;
GO

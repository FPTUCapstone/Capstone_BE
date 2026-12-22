using System.Data;
using System.Reflection;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Media;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;
using TripMate.Infrastructure.Persistence.Configurations;

namespace TripMate.Infrastructure.Persistence;

public class ApplicationDbContext(
    DbContextOptions<ApplicationDbContext> options)
    : DbContext(options), IApplicationDbContext
{
    private const int SqlServerDeadlockVictimError = 1205;
    private const int SqlServerUniqueIndexError = 2601;
    private const int SqlServerUniqueConstraintError = 2627;

    public DbSet<ItineraryShare> ItineraryShares => Set<ItineraryShare>();

    public DbSet<ConversationLocationSession> ConversationLocationSessions => Set<ConversationLocationSession>();

    public DbSet<LocationShare> LocationShares => Set<LocationShare>();

    public async Task<TripMate.Application.Common.Models.Result<T>> ExecuteInSerializableResultTransactionAsync<T>(
        Func<CancellationToken, Task<TripMate.Application.Common.Models.Result<T>>> operation,
        CancellationToken cancellationToken)
    {
        return await Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            // Execution strategies can rerun the callback after an uncertain commit.
            // Always reload the durable idempotency receipt rather than re-save a stale graph.
            ChangeTracker.Clear();
            await using var transaction = await Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var result = await operation(ct);
            if (result.IsSuccess) await transaction.CommitAsync(ct);
            else
            {
                await transaction.RollbackAsync(ct);
                ChangeTracker.Clear();
            }
            return result;
        }, cancellationToken);
    }
    public DbSet<ChatGroupLeaveOperation> ChatGroupLeaveOperations => Set<ChatGroupLeaveOperation>();
    public bool HasActiveTransaction => Database.CurrentTransaction is not null;
    public async Task AcquireChatGroupLockAsync(long groupId, CancellationToken ct)
    {
        if (!HasActiveTransaction) throw new InvalidOperationException("Chat group lock requires a transaction.");
        await ChatGroups.FromSqlInterpolated($"SELECT * FROM social.ChatGroups WITH (UPDLOCK, HOLDLOCK) WHERE group_id = {groupId}").LoadAsync(ct);
    }

    public async Task AcquireBookingLockAsync(long bookingId, CancellationToken ct)
    {
        if (!HasActiveTransaction) throw new InvalidOperationException("Booking lock requires a transaction.");
        await Bookings.FromSqlInterpolated($"SELECT * FROM commerce.Bookings WITH (UPDLOCK, HOLDLOCK) WHERE booking_id = {bookingId}").LoadAsync(ct);
    }

    public Task ReloadBookingAsync(Booking booking, CancellationToken ct) => Entry(booking).ReloadAsync(ct);

    public DbSet<ChatGroup> ChatGroups => Set<ChatGroup>();
    public DbSet<ChatGroupMember> ChatGroupMembers => Set<ChatGroupMember>();
    public DbSet<ChatGroupMessage> ChatGroupMessages => Set<ChatGroupMessage>();

    public DbSet<Friendship> Friendships => Set<Friendship>();

    public bool IsFriendshipPairUniqueConflict(DbUpdateException exception) =>
        IsUniqueViolationOn(exception, FriendshipConfiguration.PairIndexName);

    public DbSet<DirectConversation> DirectConversations => Set<DirectConversation>();

    public DbSet<DirectMessage> DirectMessages => Set<DirectMessage>();

    public DbSet<User> Users => Set<User>();

    public DbSet<OperatorContract> OperatorContracts => Set<OperatorContract>();
    public DbSet<OperatorContractSigningChallenge> OperatorContractSigningChallenges => Set<OperatorContractSigningChallenge>();
    public DbSet<OperatorContractLegacyExemption> OperatorContractLegacyExemptions => Set<OperatorContractLegacyExemption>();

    public async Task LockOperatorContractChallengeAsync(Guid challengeId, CancellationToken cancellationToken)
    {
        if (Database.CurrentTransaction is null)
            throw new InvalidOperationException("Challenge verification requires an explicit database transaction.");
        if (challengeId == Guid.Empty) throw new ArgumentException("A challenge identity is required.", nameof(challengeId));
        await Database.ExecuteSqlInterpolatedAsync(
            $"SELECT challenge_id FROM admin.OperatorContractSigningChallenges WITH (UPDLOCK,HOLDLOCK) WHERE challenge_id={challengeId};",
            cancellationToken);
    }

    public DbSet<OperatorContractTemplate> OperatorContractTemplates => Set<OperatorContractTemplate>();

    public DbSet<ContractTemplatePublicationHead> ContractTemplatePublicationHeads => Set<ContractTemplatePublicationHead>();

    public DbSet<ContractTemplateRenderJob> ContractTemplateRenderJobs => Set<ContractTemplateRenderJob>();

    public DbSet<TravelerProfile> TravelerProfiles => Set<TravelerProfile>();
    public DbSet<TravelerRefundAccount> TravelerRefundAccounts => Set<TravelerRefundAccount>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<UserUnlockOperation> UserUnlockOperations => Set<UserUnlockOperation>();

    public DbSet<PoiCategory> PoiCategories => Set<PoiCategory>();
    public DbSet<PoiGuideRevision> PoiGuideRevisions => Set<PoiGuideRevision>();
    public DbSet<PoiGuideEvidence> PoiGuideEvidence => Set<PoiGuideEvidence>();

    public DbSet<PointOfInterest> PointsOfInterest => Set<PointOfInterest>();
    public DbSet<StayListing> StayListings => Set<StayListing>();
    public DbSet<StayInquiry> StayInquiries => Set<StayInquiry>();
    public DbSet<StayOwnershipClaim> StayOwnershipClaims => Set<StayOwnershipClaim>();

    public DbSet<RouteSegment> RouteSegments => Set<RouteSegment>();

    public DbSet<PoiOpeningHour> PoiOpeningHours => Set<PoiOpeningHour>();
    public DbSet<PoiOpeningBreak> PoiOpeningBreaks => Set<PoiOpeningBreak>();
    public DbSet<PoiOpeningException> PoiOpeningExceptions => Set<PoiOpeningException>();

    public DbSet<Tag> Tags => Set<Tag>();

    public DbSet<PoiTag> PoiTags => Set<PoiTag>();

    public DbSet<OperatorProfile> OperatorProfiles => Set<OperatorProfile>();

    public DbSet<OperatorDocument> OperatorDocuments => Set<OperatorDocument>();

    public DbSet<Tour> Tours => Set<Tour>();
    public DbSet<TourContractVersion> TourContractVersions => Set<TourContractVersion>();
    public DbSet<BookingContractAcceptance> BookingContractAcceptances => Set<BookingContractAcceptance>();

    public DbSet<TourCategory> TourCategories => Set<TourCategory>();

    public DbSet<TourSchedule> TourSchedules => Set<TourSchedule>();

    public DbSet<TourPackageCreateOperation> TourPackageCreateOperations =>
        Set<TourPackageCreateOperation>();

    public DbSet<TourDepartureCreateOperation> TourDepartureCreateOperations =>
        Set<TourDepartureCreateOperation>();

    public DbSet<TourPendingChangeSet> TourPendingChangeSets => Set<TourPendingChangeSet>();

    public DbSet<CancellationPolicyTemplate> CancellationPolicyTemplates =>
        Set<CancellationPolicyTemplate>();

    public DbSet<TourCancellationPolicyRule> TourCancellationPolicyRules =>
        Set<TourCancellationPolicyRule>();

    public DbSet<TourItineraryItem> TourItineraryItems => Set<TourItineraryItem>();

    public DbSet<Destination> Destinations => Set<Destination>();

    public DbSet<TourDestination> TourDestinations => Set<TourDestination>();

    public DbSet<TourMedia> TourMedia => Set<TourMedia>();

    public DbSet<TourMediaUploadOperation> TourMediaUploadOperations =>
        Set<TourMediaUploadOperation>();

    public DbSet<TourMediaCleanupOutboxItem> TourMediaCleanupOutbox =>
        Set<TourMediaCleanupOutboxItem>();

    public DbSet<TourMarketPriceReference> TourMarketPriceReferences =>
        Set<TourMarketPriceReference>();

    public DbSet<TourSearchIndexOutboxItem> TourSearchIndexOutbox =>
        Set<TourSearchIndexOutboxItem>();

    public void EnqueueTourSearchIndexSync(long tourId, DateTimeOffset requestedAtUtc)
    {
        if (tourId <= 0)
        {
            return;
        }

        bool alreadyQueuedInUnitOfWork = ChangeTracker.Entries<TourSearchIndexOutboxItem>()
            .Any(entry => entry.State == EntityState.Added && entry.Entity.TourId == tourId);
        if (alreadyQueuedInUnitOfWork)
        {
            return;
        }

        TourSearchIndexOutbox.Add(TourSearchIndexOutboxItem.Create(tourId, requestedAtUtc));
    }

    public bool SupportsSqlServerCollation => Database.IsSqlServer();

    public DbSet<TourSearchRequest> TourSearchRequests => Set<TourSearchRequest>();

    public DbSet<TourRecommendationLog> TourRecommendationLogs => Set<TourRecommendationLog>();

    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<TourApprovalNotice> TourApprovalNotices => Set<TourApprovalNotice>();
    public DbSet<TourRejectionNotice> TourRejectionNotices => Set<TourRejectionNotice>();

    public DbSet<PushDeviceToken> PushDeviceTokens => Set<PushDeviceToken>();

    public DbSet<PoiPhoto> PoiPhotos => Set<PoiPhoto>();

    public DbSet<Review> Reviews => Set<Review>();

    public DbSet<TripReview> TripReviews => Set<TripReview>();
    public DbSet<TripReviewMediaOperation> TripReviewMediaOperations => Set<TripReviewMediaOperation>();
    public DbSet<TripReviewMedia> TripReviewMedia => Set<TripReviewMedia>();

    public DbSet<Message> Messages => Set<Message>();

    public DbSet<ServiceProvider> ServiceProviders => Set<ServiceProvider>();

    public DbSet<ProviderPoiLink> ProviderPoiLinks => Set<ProviderPoiLink>();

    public DbSet<CommercialService> CommercialServices => Set<CommercialService>();
    public DbSet<ServiceAvailability> ServiceAvailability => Set<ServiceAvailability>();
    public DbSet<ServiceBooking> ServiceBookings => Set<ServiceBooking>();
    public DbSet<ServiceCommissionStatement> ServiceCommissionStatements => Set<ServiceCommissionStatement>();

    public DbSet<ServicePaymentAttempt> ServicePaymentAttempts => Set<ServicePaymentAttempt>();
    public DbSet<ServiceOffer> ServiceOffers => Set<ServiceOffer>();

    public DbSet<ServiceProviderRequestOperation> ServiceProviderRequestOperations =>
        Set<ServiceProviderRequestOperation>();
    public DbSet<ClosedStatisticalPeriod> ClosedStatisticalPeriods => Set<ClosedStatisticalPeriod>();
    public DbSet<StatisticalReportSnapshot> StatisticalReportSnapshots => Set<StatisticalReportSnapshot>();
    public DbSet<StatisticalReportExportOperation> StatisticalReportExportOperations => Set<StatisticalReportExportOperation>();

    public DbSet<Voucher> Vouchers => Set<Voucher>();

    public DbSet<Booking> Bookings => Set<Booking>();

    public DbSet<BookingParticipant> BookingParticipants => Set<BookingParticipant>();

    public DbSet<VoucherRedemption> VoucherRedemptions => Set<VoucherRedemption>();

    public DbSet<TourBookingCreateOperation> TourBookingCreateOperations => Set<TourBookingCreateOperation>();
    public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
    public DbSet<Refund> Refunds => Set<Refund>();
    public DbSet<PostTripComplaint> PostTripComplaints => Set<PostTripComplaint>();
    public DbSet<ComplaintStaffReviewEvent> ComplaintStaffReviewEvents => Set<ComplaintStaffReviewEvent>();
    public DbSet<ComplaintEvidence> ComplaintEvidence => Set<ComplaintEvidence>();
    public DbSet<PostTripComplaintSubmissionOperation> PostTripComplaintSubmissionOperations => Set<PostTripComplaintSubmissionOperation>();
    public DbSet<PostTripComplaintEvidenceAmendmentOperation> PostTripComplaintEvidenceAmendmentOperations => Set<PostTripComplaintEvidenceAmendmentOperation>();
    public DbSet<PostTripComplaintResponseOperation> PostTripComplaintResponseOperations => Set<PostTripComplaintResponseOperation>();
    public DbSet<PostTripComplaintNegotiationEvent> PostTripComplaintNegotiationEvents => Set<PostTripComplaintNegotiationEvent>();
    public DbSet<EmergencyTourCancellationOperation> EmergencyTourCancellationOperations =>
        Set<EmergencyTourCancellationOperation>();
    public DbSet<RefundManualCompletionOperation> RefundManualCompletionOperations =>
        Set<RefundManualCompletionOperation>();
    public DbSet<RevenueExport> RevenueExports => Set<RevenueExport>();

    public DbSet<Ticket> Tickets => Set<Ticket>();

    public DbSet<TicketQrCode> TicketQrCodes => Set<TicketQrCode>();

    public DbSet<CheckInLog> CheckInLogs => Set<CheckInLog>();
    public DbSet<BookingParticipantCheckIn> BookingParticipantCheckIns => Set<BookingParticipantCheckIn>();
    public DbSet<ItineraryPreTripCheck> ItineraryPreTripChecks => Set<ItineraryPreTripCheck>();
    public DbSet<BookingCancellationOperation> BookingCancellationOperations =>
        Set<BookingCancellationOperation>();

    /// <summary>
    /// UC-29 / BR-86: cancelling a booking invalidates its QR immediately. Runs inside the caller's
    /// cancellation transaction. commerce.TicketQrCodes has no revocation timestamp column, so
    /// <paramref name="revokedAtUtc"/> is not stored.
    /// </summary>
    public Task<int> RevokeActiveTicketQrCodesAsync(long bookingId, DateTimeOffset revokedAtUtc,
        CancellationToken cancellationToken) =>
        TicketQrCodes
            .Where(code => code.Status == TicketQrCodeStatus.Active
                && Tickets.Any(ticket => ticket.Id == code.TicketId && ticket.BookingId == bookingId))
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(code => code.Status, TicketQrCodeStatus.Revoked),
                cancellationToken);

    public Task<int> RevokeRefreshTokenAsync(
        string tokenHash,
        DateTimeOffset revokedAtUtc,
        CancellationToken cancellationToken) =>
        RefreshTokens
            .Where(token => token.TokenHash == tokenHash && token.RevokedAtUtc == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(token => token.RevokedAtUtc, revokedAtUtc),
                cancellationToken);

    public Task<int> RevokeAllRefreshTokensForUserAsync(
        long userId,
        DateTimeOffset revokedAtUtc,
        CancellationToken cancellationToken) =>
        RefreshTokens
            .Where(token => token.UserId == userId && token.RevokedAtUtc == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(token => token.RevokedAtUtc, revokedAtUtc),
                cancellationToken);

    public async Task<DateTimeOffset?> RecordFailedLoginAsync(
        long userId,
        int maxAttempts,
        DateTimeOffset lockoutEndUtc,
        CancellationToken cancellationToken)
    {
        // One UPDATE statement: SQL Server evaluates every SET against the pre-update row, so
        // concurrent wrong passwords can never lose a count.
        await Users
            .Where(user => user.Id == userId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(
                        user => user.LockoutEndUtc,
                        user => user.FailedLoginAttempts + 1 >= maxAttempts ? lockoutEndUtc : user.LockoutEndUtc)
                    .SetProperty(
                        user => user.FailedLoginAttempts,
                        user => user.FailedLoginAttempts + 1 >= maxAttempts ? 0 : user.FailedLoginAttempts + 1),
                cancellationToken);

        return await Users
            .AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => user.LockoutEndUtc)
            .SingleAsync(cancellationToken);
    }

    public Task<int> DeleteSignOutAuditEventsBeforeAsync(
        DateTimeOffset cutoffUtc,
        CancellationToken cancellationToken) =>
        AuditLogs
            .Where(audit =>
                audit.ActionType == TripMate.Domain.Common.AuditActionTypes.AuthSignOut &&
                audit.CreatedAtUtc < cutoffUtc)
            .ExecuteDeleteAsync(cancellationToken);

    public Task AcquireTourSubmissionLockAsync(long tourId, CancellationToken cancellationToken) =>
        new SqlServerTourMediaUploadLock(this).AcquireTourAsync(tourId, cancellationToken);

    public async Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
        => await ExecuteInTransactionAsync(operation, IsolationLevel.ReadCommitted, cancellationToken);

    /// <summary>UC-04 BR-02 race recovery: drop all tracked entities so a failed save's
    /// leftover Added entries are never re-saved on a retry.</summary>
    public void ClearTrackedEntities()
        => ChangeTracker.Clear();

    public void MarkTripSessionProgressForConcurrencyCheck(TripSession session)
        => Entry(session).Property(candidate => candidate.FsmState).IsModified = true;

    public async Task<T> ExecuteInSerializableTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
        => await ExecuteInTransactionAsync(operation, IsolationLevel.Serializable, cancellationToken);

    public async Task<T> ExecuteWithSerializableReadsAsync<T>(
        Func<CancellationToken, Task<T>> reads,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var transaction = Database.CurrentTransaction
            ?? throw new InvalidOperationException("Serializable reads must run inside an open transaction.");
        var isolationLevel = transaction.GetDbTransaction().IsolationLevel;
        if (isolationLevel == IsolationLevel.Serializable)
        {
            return await reads(cancellationToken);
        }

        if (isolationLevel != IsolationLevel.ReadCommitted)
        {
            throw new NotSupportedException($"Serializable reads cannot be raised from {isolationLevel}.");
        }

        // SQL Server holds every lock taken under SERIALIZABLE until the transaction ends, even
        // after the level is lowered again, so only these reads pay for key-range locking.
        await Database.ExecuteSqlRawAsync("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;", cancellationToken);
        var result = await reads(cancellationToken);
        await Database.ExecuteSqlRawAsync("SET TRANSACTION ISOLATION LEVEL READ COMMITTED;", cancellationToken);
        return result;
    }

    public bool IsDeadlock(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException { Number: SqlServerDeadlockVictimError })
            {
                return true;
            }
        }

        return false;
    }

    public bool IsSourceBookingUniqueConflict(DbUpdateException exception) =>
        IsUniqueViolationOn(exception, ItineraryConfiguration.SourceBookingIndexName);

    // The v7 batch_uuid constraint has a system-generated name, so the tables are matched too: on these two tables
    // the only unique keys are the batch id and the per-Traveler client record key, both lost-race signals.
    public bool IsOfflineSyncUniqueConflict(DbUpdateException exception) =>
        IsUniqueViolationOn(exception,
            OfflineSyncItemConfiguration.ClientRecordIndexName,
            OfflineSyncBatchConfiguration.BatchUuidIndexName,
            "trip.OfflineSyncBatches",
            "trip.OfflineSyncItems");

    public bool IsCommissionReceiptReferenceConflict(DbUpdateException exception) =>
        IsUniqueViolationOn(exception, ServiceCommissionStatementConfiguration.VerifiedBankReferenceIndex);

    public bool IsEmergencyDecisionUniqueConflict(DbUpdateException exception) =>
        IsUniqueViolationOn(exception,
            EmergencyTourCancellationOperationConfiguration.ScheduleIndexName,
            EmergencyTourCancellationOperationConfiguration.ActorCommandIndexName);

    public bool IsPreTripCheckUniqueConflict(DbUpdateException exception) =>
        IsUniqueViolationOn(exception, ItineraryPreTripCheckConfiguration.ChainDateIndexName);

    public bool IsContractTemplatePublicationConflict(Exception exception) =>
        IsUniqueViolationOn(exception,
            "UX_OperatorContractTemplates_Published",
            "UX_OperatorContractTemplates_Version",
            "UX_OperatorContractTemplates_PublicationKey");

    public bool IsOperatorContractUniqueConflict(Exception exception) =>
        IsUniqueViolationOn(exception, "UX_OperatorContracts_Current", "UX_OperatorContracts_SigningOperation");

    public bool IsRouteUniqueConflict(Exception exception) =>
        IsUniqueViolationOn(exception, RouteSegmentConfiguration.RouteTripleIndexName);

    public bool IsRouteSubmissionUniqueConflict(Exception exception) =>
        IsUniqueViolationOn(exception, RouteSegmentConfiguration.ActorOperationIndexName);

    private static bool IsUniqueViolationOn(Exception exception, params string[] indexNames)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException { Number: SqlServerUniqueIndexError or SqlServerUniqueConstraintError } sqlException
                && indexNames.Any(name => sqlException.Message.Contains($"'{name}'", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    public async Task FinalizeOperatorDocumentCleanupReservationsAsync(
        IReadOnlyCollection<string> publicIds,
        CancellationToken cancellationToken)
    {
        foreach (string publicId in publicIds)
        {
            string lockResource = OperatorDocumentCleanupLock.ForPublicId(publicId);
            int affected = await Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @lockResult INT;
                EXEC @lockResult = sp_getapplock
                    @Resource = {lockResource},
                    @LockMode = 'Exclusive',
                    @LockOwner = 'Transaction',
                    @LockTimeout = 10000;

                IF @lockResult < 0
                    THROW 51001, 'Could not finalize the operator document cleanup reservation.', 1;

                DELETE FROM dbo.OperatorDocumentCleanupOutbox
                WHERE public_id = {publicId};
                """, cancellationToken);

            if (affected != 1)
            {
                throw new InvalidOperationException(
                    "The operator document cleanup reservation was consumed before registration committed.");
            }
        }
    }

    public async Task FinalizeTravelerAvatarReservationAsync(string publicId, CancellationToken cancellationToken)
    {
        string resource = TravelerAvatarCleanupLock.ForPublicId(publicId);
        int affected = await Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result INT;
            EXEC @result = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive',
                @LockOwner = 'Transaction', @LockTimeout = 10000;
            IF @result < 0 THROW 51001, 'Avatar cleanup lock unavailable.', 1;
            DELETE FROM dbo.TravelerAvatarCleanupOutbox WHERE public_id = {publicId};
            """, cancellationToken);
        if (affected != 1) throw new InvalidOperationException("Avatar reservation was consumed before commit.");
    }

    public async Task EnqueueTravelerAvatarCleanupAsync(string publicId, DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        await Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.TravelerAvatarCleanupOutbox (public_id, not_before_at)
            VALUES ({publicId}, {nowUtc.UtcDateTime});
            """, cancellationToken);
    }

    private async Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        IsolationLevel isolationLevel,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);

        var executionStrategy = Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async strategyCancellationToken =>
        {
            await using var transaction = await Database.BeginTransactionAsync(
                isolationLevel,
                strategyCancellationToken);
            var result = await operation(strategyCancellationToken);
            await transaction.CommitAsync(strategyCancellationToken);
            return result;
        }, cancellationToken);
    }

    public DbSet<TravelGroup> TravelGroups => Set<TravelGroup>();

    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();
    public DbSet<GroupLocation> GroupLocations => Set<GroupLocation>();

    public DbSet<GroupMessage> GroupMessages => Set<GroupMessage>();

    public DbSet<GroupMessageEditOperation> GroupMessageEditOperations => Set<GroupMessageEditOperation>();

    public DbSet<GroupMessageReadReceipt> GroupMessageReadReceipts => Set<GroupMessageReadReceipt>();

    public DbSet<GroupRollCallCheckin> GroupRollCallCheckins => Set<GroupRollCallCheckin>();

    public DbSet<GroupSplitBillPayment> GroupSplitBillPayments => Set<GroupSplitBillPayment>();

    public DbSet<GroupPollVote> GroupPollVotes => Set<GroupPollVote>();

    public DbSet<Itinerary> Itineraries => Set<Itinerary>();

    public DbSet<ItineraryItem> ItineraryItems => Set<ItineraryItem>();

    public DbSet<SchedulingRequest> SchedulingRequests => Set<SchedulingRequest>();

    public DbSet<Trip> Trips => Set<Trip>();

    public DbSet<RecommendationBehaviorEvent> RecommendationBehaviorEvents =>
        Set<RecommendationBehaviorEvent>();

    public DbSet<PoiFavorite> PoiFavorites => Set<PoiFavorite>();

    public DbSet<PoiVisitedMark> PoiVisitedMarks => Set<PoiVisitedMark>();

    public DbSet<TravelGroupCreationRequest> TravelGroupCreationRequests => Set<TravelGroupCreationRequest>();

    public DbSet<GroupInvitation> GroupInvitations => Set<GroupInvitation>();

    public DbSet<GroupInvitationOperation> GroupInvitationOperations => Set<GroupInvitationOperation>();

    public DbSet<GroupJoinOperation> GroupJoinOperations => Set<GroupJoinOperation>();

    public DbSet<GroupLeaveOperation> GroupLeaveOperations => Set<GroupLeaveOperation>();

    public DbSet<GroupMemberRemovalOperation> GroupMemberRemovalOperations => Set<GroupMemberRemovalOperation>();

    public DbSet<ItineraryVersionOperation> ItineraryVersionOperations => Set<ItineraryVersionOperation>();

    public DbSet<SystemConfig> SystemConfigs => Set<SystemConfig>();

    public DbSet<LandingContentVersion> LandingContentVersions => Set<LandingContentVersion>();

    public DbSet<TripSession> TripSessions => Set<TripSession>();

    public DbSet<TripSessionItem> TripSessionItems => Set<TripSessionItem>();

    public DbSet<Incident> Incidents => Set<Incident>();

    public DbSet<AlertDeliveryWork> AlertDeliveryWork => Set<AlertDeliveryWork>();

    public DbSet<TripStateHistory> TripStateHistories => Set<TripStateHistory>();

    public DbSet<TripLocationLog> TripLocationLogs => Set<TripLocationLog>();

    public DbSet<OfflineSyncBatch> OfflineSyncBatches => Set<OfflineSyncBatch>();

    public DbSet<OfflineSyncItem> OfflineSyncItems => Set<OfflineSyncItem>();

    public DbSet<WeatherEvent> WeatherEvents => Set<WeatherEvent>();

    public DbSet<WeatherAlertInboxItem> WeatherAlertInboxItems => Set<WeatherAlertInboxItem>();


    public DbSet<WeatherSafetyReview> WeatherSafetyReviews => Set<WeatherSafetyReview>();

    public DbSet<WeatherLocationMapping> WeatherLocationMappings => Set<WeatherLocationMapping>();

    public DbSet<ReroutingEvent> ReroutingEvents => Set<ReroutingEvent>();

    public DbSet<PayoutAdjustment> PayoutAdjustments => Set<PayoutAdjustment>();

    // DAILY-PAYOUT-TRANSFER (Task 2)
    public DbSet<PayoutRun> PayoutRuns => Set<PayoutRun>();

    public DbSet<PayoutBatch> PayoutBatches => Set<PayoutBatch>();

    public DbSet<PayoutSettlement> PayoutSettlements => Set<PayoutSettlement>();

    public DbSet<PayoutSettlementAttempt> PayoutSettlementAttempts => Set<PayoutSettlementAttempt>();

    public DbSet<TourOperatorDebt> TourOperatorDebts => Set<TourOperatorDebt>();

    public DbSet<PayoutReconciliationItem> PayoutReconciliationItems => Set<PayoutReconciliationItem>();

    // Direct Operator Payment, Refund and Commission (Phase 1 Task 5)
    public DbSet<OperatorPaymentChannel> OperatorPaymentChannels => Set<OperatorPaymentChannel>();
    public DbSet<OperatorPaymentMerchantClaim> OperatorPaymentMerchantClaims => Set<OperatorPaymentMerchantClaim>();
    public bool IsPaymentMerchantUniqueConflict(DbUpdateException exception) =>
        IsUniqueViolationOn(exception, OperatorPaymentMerchantClaim.KeyConstraintName);
    public DbSet<DirectRefundCase> DirectRefundCases => Set<DirectRefundCase>();
    public DbSet<DirectRefundTransfer> DirectRefundTransfers => Set<DirectRefundTransfer>();
    public DbSet<DirectRefundEvidence> DirectRefundEvidences => Set<DirectRefundEvidence>();
    public DbSet<DirectCommissionStatement> DirectCommissionStatements => Set<DirectCommissionStatement>();
    public DbSet<DirectCommissionCalculation> DirectCommissionCalculations => Set<DirectCommissionCalculation>();
    public DbSet<DirectCommissionLedgerEntry> DirectCommissionLedgerEntries => Set<DirectCommissionLedgerEntry>();
    public async Task LockDirectCommissionIssuerAsync(long tourOperatorUserId, CancellationToken cancellationToken)
    {
        if (Database.CurrentTransaction is null) throw new InvalidOperationException("Commission issuance requires a transaction.");
        string resource = $"direct-commission-issuer:{tourOperatorUserId}";
        await Database.ExecuteSqlInterpolatedAsync($"DECLARE @result int; EXEC @result = sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000; IF @result < 0 THROW 51001, 'Commission issuer lock unavailable.', 1;", cancellationToken);
    }
    public DbSet<CommissionPaymentAttempt> CommissionPaymentAttempts => Set<CommissionPaymentAttempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(
            Assembly.GetExecutingAssembly());

        base.OnModelCreating(modelBuilder);
    }
}
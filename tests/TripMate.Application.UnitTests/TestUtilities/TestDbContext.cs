using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Domain.Entities;

namespace TripMate.Application.UnitTests.TestUtilities;

/// <summary>
/// Minimal InMemory-backed stand-in for the real EF Core DbContext.
/// </summary>
public class TestDbContext(
    DbContextOptions<TestDbContext> options)
    : DbContext(options), IApplicationDbContext
{
    private int _resultTransactionDepth;
    private long _persistedRowCount;
    public bool HasActiveTransaction => _resultTransactionDepth > 0;
    public DbSet<ChatGroupLeaveOperation> ChatGroupLeaveOperations => Set<ChatGroupLeaveOperation>();
    public DbSet<StayListing> StayListings => Set<StayListing>();
    public DbSet<StayInquiry> StayInquiries => Set<StayInquiry>();
    public DbSet<StayOwnershipClaim> StayOwnershipClaims => Set<StayOwnershipClaim>();

    // InMemory can exercise authorization/handler flow, not SQL locking or rollback.
    // Fail explicitly if a failed operation already saved data; atomicity belongs to SQL tests.
    public Task AcquireChatGroupLockAsync(long groupId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!HasActiveTransaction) throw new InvalidOperationException("A test result transaction is required.");
        return Task.CompletedTask;
    }

    public Task AcquireBookingLockAsync(long bookingId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!HasActiveTransaction && !IsExecutingSerializableTransaction)
            throw new InvalidOperationException("A test transaction is required.");
        return Task.CompletedTask;
    }

    public Task ReloadBookingAsync(Booking booking, CancellationToken cancellationToken) =>
        Entry(booking).ReloadAsync(cancellationToken);

    public Task<TripMate.Application.Common.Models.Result<T>> ExecuteInSerializableResultTransactionAsync<T>(
        Func<CancellationToken, Task<TripMate.Application.Common.Models.Result<T>>> operation,
        CancellationToken cancellationToken) => ExecuteInSerializableTransactionAsync(async token =>
        {
            var before = _persistedRowCount;
            _resultTransactionDepth++;
            try
            {
                var result = await operation(token);
                if (result.IsFailure)
                {
                    ChangeTracker.Clear();
                    if (_persistedRowCount != before)
                        throw new NotSupportedException("Rollback after persistence requires a SQL Server test.");
                }
                return result;
            }
            finally { _resultTransactionDepth--; }
        }, cancellationToken);

    public DbSet<ItineraryShare> ItineraryShares => Set<ItineraryShare>();
    public DbSet<ChatGroup> ChatGroups => Set<ChatGroup>();
    public DbSet<ChatGroupMember> ChatGroupMembers => Set<ChatGroupMember>();
    public DbSet<ChatGroupMessage> ChatGroupMessages => Set<ChatGroupMessage>();

    public DbSet<Friendship> Friendships => Set<Friendship>();

    public DbSet<DirectConversation> DirectConversations => Set<DirectConversation>();

    public DbSet<DirectMessage> DirectMessages => Set<DirectMessage>();

    public DbSet<User> Users => Set<User>();

    public DbSet<TravelerProfile> TravelerProfiles => Set<TravelerProfile>();
    public DbSet<TravelerRefundAccount> TravelerRefundAccounts => Set<TravelerRefundAccount>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<UserUnlockOperation> UserUnlockOperations => Set<UserUnlockOperation>();

    public DbSet<PoiCategory> PoiCategories => Set<PoiCategory>();
    public DbSet<PoiGuideRevision> PoiGuideRevisions => Set<PoiGuideRevision>();
    public DbSet<PoiGuideEvidence> PoiGuideEvidence => Set<PoiGuideEvidence>();

    public DbSet<PointOfInterest> PointsOfInterest => Set<PointOfInterest>();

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

    public DbSet<TourSearchIndexOutboxItem> TourSearchIndexOutbox => Set<TourSearchIndexOutboxItem>();

    public void EnqueueTourSearchIndexSync(long tourId, DateTimeOffset requestedAtUtc)
    {
        if (tourId <= 0)
        {
            return;
        }

        bool alreadyQueued = ChangeTracker.Entries<TourSearchIndexOutboxItem>()
            .Any(entry => entry.State == EntityState.Added && entry.Entity.TourId == tourId);
        if (!alreadyQueued)
        {
            TourSearchIndexOutbox.Add(TourSearchIndexOutboxItem.Create(tourId, requestedAtUtc));
        }
    }

    public DbSet<TourSchedule> TourSchedules => Set<TourSchedule>();

    public DbSet<TourItineraryItem> TourItineraryItems => Set<TourItineraryItem>();

    public DbSet<TourPackageCreateOperation> TourPackageCreateOperations =>
        Set<TourPackageCreateOperation>();

    public DbSet<TourDepartureCreateOperation> TourDepartureCreateOperations =>
        Set<TourDepartureCreateOperation>();

    public DbSet<TourPendingChangeSet> TourPendingChangeSets => Set<TourPendingChangeSet>();

    public DbSet<CancellationPolicyTemplate> CancellationPolicyTemplates =>
        Set<CancellationPolicyTemplate>();

    public DbSet<TourCancellationPolicyRule> TourCancellationPolicyRules =>
        Set<TourCancellationPolicyRule>();

    public DbSet<Destination> Destinations => Set<Destination>();

    public DbSet<TourDestination> TourDestinations => Set<TourDestination>();

    public DbSet<TourMedia> TourMedia => Set<TourMedia>();

    public DbSet<TourMediaUploadOperation> TourMediaUploadOperations =>
        Set<TourMediaUploadOperation>();

    public DbSet<TourMediaCleanupOutboxItem> TourMediaCleanupOutbox =>
        Set<TourMediaCleanupOutboxItem>();

    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<TourApprovalNotice> TourApprovalNotices => Set<TourApprovalNotice>();
    public DbSet<TourRejectionNotice> TourRejectionNotices => Set<TourRejectionNotice>();

    public DbSet<PushDeviceToken> PushDeviceTokens => Set<PushDeviceToken>();

    public DbSet<PoiPhoto> PoiPhotos => Set<PoiPhoto>();

    public DbSet<Review> Reviews => Set<Review>();

    public DbSet<TripReview> TripReviews => Set<TripReview>();
    public DbSet<TripReviewMedia> TripReviewMedia => Set<TripReviewMedia>();

    public DbSet<Message> Messages => Set<Message>();

    public DbSet<ServiceProvider> ServiceProviders => Set<ServiceProvider>();

    public DbSet<ProviderPoiLink> ProviderPoiLinks => Set<ProviderPoiLink>();

    public DbSet<CommercialService> CommercialServices => Set<CommercialService>();

    public DbSet<Voucher> Vouchers => Set<Voucher>();

    public DbSet<Booking> Bookings => Set<Booking>();

    public DbSet<BookingParticipant> BookingParticipants => Set<BookingParticipant>();

    public DbSet<VoucherRedemption> VoucherRedemptions => Set<VoucherRedemption>();

    public DbSet<TourBookingCreateOperation> TourBookingCreateOperations => Set<TourBookingCreateOperation>();
    public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
    public DbSet<Refund> Refunds => Set<Refund>();
    public DbSet<DirectRefundCase> DirectRefundCases => Set<DirectRefundCase>();
    public DbSet<DirectCommissionStatement> DirectCommissionStatements => Set<DirectCommissionStatement>();
    public DbSet<DirectCommissionCalculation> DirectCommissionCalculations => Set<DirectCommissionCalculation>();
    public DbSet<DirectCommissionLedgerEntry> DirectCommissionLedgerEntries => Set<DirectCommissionLedgerEntry>();
    public DbSet<ComplaintStaffReviewEvent> ComplaintStaffReviewEvents => Set<ComplaintStaffReviewEvent>();
    public DbSet<CommissionPaymentAttempt> CommissionPaymentAttempts => Set<CommissionPaymentAttempt>();
    public DbSet<PostTripComplaint> PostTripComplaints => Set<PostTripComplaint>();
    public DbSet<ComplaintEvidence> ComplaintEvidence => Set<ComplaintEvidence>();
    public DbSet<PostTripComplaintSubmissionOperation> PostTripComplaintSubmissionOperations => Set<PostTripComplaintSubmissionOperation>();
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

    public DbSet<TravelGroupCreationRequest> TravelGroupCreationRequests => Set<TravelGroupCreationRequest>();

    public DbSet<GroupInvitation> GroupInvitations => Set<GroupInvitation>();

    public DbSet<GroupInvitationOperation> GroupInvitationOperations => Set<GroupInvitationOperation>();

    public DbSet<GroupJoinOperation> GroupJoinOperations => Set<GroupJoinOperation>();

    public DbSet<GroupLeaveOperation> GroupLeaveOperations => Set<GroupLeaveOperation>();

    public DbSet<GroupMemberRemovalOperation> GroupMemberRemovalOperations => Set<GroupMemberRemovalOperation>();

    public DbSet<ItineraryVersionOperation> ItineraryVersionOperations => Set<ItineraryVersionOperation>();

    public DbSet<SystemConfig> SystemConfigs => Set<SystemConfig>();

    public DbSet<LandingContentVersion> LandingContentVersions => Set<LandingContentVersion>();

    public DbSet<TourSearchRequest> TourSearchRequests => Set<TourSearchRequest>();

    public DbSet<TourRecommendationLog> TourRecommendationLogs => Set<TourRecommendationLog>();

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

    public DbSet<PayoutRun> PayoutRuns => Set<PayoutRun>();

    public DbSet<PayoutBatch> PayoutBatches => Set<PayoutBatch>();

    public DbSet<PayoutSettlement> PayoutSettlements => Set<PayoutSettlement>();

    public DbSet<PayoutSettlementAttempt> PayoutSettlementAttempts => Set<PayoutSettlementAttempt>();

    public DbSet<TourOperatorDebt> TourOperatorDebts => Set<TourOperatorDebt>();


    public DbSet<PayoutReconciliationItem> PayoutReconciliationItems => Set<PayoutReconciliationItem>();

    public DbSet<OperatorPaymentChannel> OperatorPaymentChannels => Set<OperatorPaymentChannel>();
    public DbSet<OperatorPaymentMerchantClaim> OperatorPaymentMerchantClaims => Set<OperatorPaymentMerchantClaim>();

    public DbSet<ServiceBooking> ServiceBookings => Set<ServiceBooking>();
    public DbSet<ServicePaymentAttempt> ServicePaymentAttempts => Set<ServicePaymentAttempt>();
    public DbSet<ServiceOffer> ServiceOffers => Set<ServiceOffer>();
    public DbSet<ServiceAvailability> ServiceAvailability => Set<ServiceAvailability>();

    public DbSet<ServiceCommissionStatement> ServiceCommissionStatements => Set<ServiceCommissionStatement>();

    public DbSet<ClosedStatisticalPeriod> ClosedStatisticalPeriods => Set<ClosedStatisticalPeriod>();

    public DbSet<StatisticalReportSnapshot> StatisticalReportSnapshots => Set<StatisticalReportSnapshot>();

    public DbSet<StatisticalReportExportOperation> StatisticalReportExportOperations =>
        Set<StatisticalReportExportOperation>();

    public int TransactionExecutionCount { get; private set; }

    public bool IsExecutingSerializableTransaction { get; private set; }

    public int SerializableReadCount { get; private set; }

    public int SaveChangesAsyncCallCount { get; private set; }

    public List<string> FinalizedOperatorDocumentCleanupPublicIds { get; } = [];

    public List<string> FinalizedTravelerAvatarPublicIds { get; } = [];

    public List<string> EnqueuedTravelerAvatarPublicIds { get; } = [];

    public List<long> RevokedTicketQrBookingIds { get; } = [];

    public bool ThrowOnSaveConcurrency { get; set; }

    /// <summary>
    /// Receives the 1-based SaveChangesAsync attempt number and returns the exception to
    /// throw for that attempt (null = save normally). Lets tests simulate persistence
    /// failures deterministically without constructing SqlException.
    /// </summary>
    public Func<int, Exception?>? SaveChangesAttemptFailureFactory { get; set; }

    public Func<int, Exception?>? SerializableTransactionCompletionFailureFactory { get; set; }

    public Func<int, Exception?>? TransactionCompletionFailureFactory { get; set; }

    /// <summary>
    /// Called before each save; a returned exception is thrown instead of saving. Lets a test simulate
    /// a unique-index conflict that the in-memory provider cannot enforce.
    /// </summary>
    public Func<Exception?>? SaveChangesFailureFactory { get; set; }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        SaveChangesAsyncCallCount++;
        if ((SaveChangesFailureFactory?.Invoke() ?? SaveChangesAttemptFailureFactory?.Invoke(SaveChangesAsyncCallCount)) is { } failure)
        {
            throw failure;
        }

        if (ThrowOnSaveConcurrency) throw new DbUpdateConcurrencyException("Concurrency conflict simulated in test.");
        // InMemory does not generate SQL Server rowversion values.
        foreach (var entry in ChangeTracker.Entries<PoiGuideRevision>()
                     .Where(e => e.State is EntityState.Added or EntityState.Modified))
        {
            entry.Property(r => r.RowVersion).CurrentValue = System.Security.Cryptography.RandomNumberGenerator.GetBytes(8);
        }
        var rows = await base.SaveChangesAsync(cancellationToken);
        _persistedRowCount += rows;
        return rows;
    }

    public async Task<int> RevokeRefreshTokenAsync(
        string tokenHash,
        DateTimeOffset revokedAtUtc,
        CancellationToken cancellationToken)
    {
        var token = await RefreshTokens.SingleOrDefaultAsync(
            candidate => candidate.TokenHash == tokenHash && candidate.RevokedAtUtc == null,
            cancellationToken);
        if (token is null)
        {
            return 0;
        }

        token.RevokedAtUtc = revokedAtUtc;
        return 1;
    }

    public async Task<int> RevokeAllRefreshTokensForUserAsync(
        long userId,
        DateTimeOffset revokedAtUtc,
        CancellationToken cancellationToken)
    {
        var tokens = await RefreshTokens
            .Where(candidate => candidate.UserId == userId && candidate.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);
        foreach (var token in tokens)
        {
            token.RevokedAtUtc = revokedAtUtc;
        }

        return tokens.Count;
    }

    public async Task<DateTimeOffset?> RecordFailedLoginAsync(
        long userId,
        int maxAttempts,
        DateTimeOffset lockoutEndUtc,
        CancellationToken cancellationToken)
    {
        var user = await Users.SingleAsync(candidate => candidate.Id == userId, cancellationToken);
        if (user.FailedLoginAttempts + 1 >= maxAttempts)
        {
            user.FailedLoginAttempts = 0;
            user.LockoutEndUtc = lockoutEndUtc;
        }
        else
        {
            user.FailedLoginAttempts++;
        }

        await base.SaveChangesAsync(cancellationToken);
        return user.LockoutEndUtc;
    }

    public async Task<int> DeleteSignOutAuditEventsBeforeAsync(
        DateTimeOffset cutoffUtc,
        CancellationToken cancellationToken)
    {
        var audits = await AuditLogs
            .Where(audit =>
                audit.ActionType == TripMate.Domain.Common.AuditActionTypes.AuthSignOut &&
                audit.CreatedAtUtc < cutoffUtc)
            .ToListAsync(cancellationToken);
        AuditLogs.RemoveRange(audits);
        await SaveChangesAsync(cancellationToken);
        return audits.Count;
    }

    public Action? OnTransactionCompleted { get; set; }
    public Exception? ThrowOnTransaction { get; set; }

    public async Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        TransactionExecutionCount++;
        try
        {
            if (ThrowOnTransaction is not null)
                throw ThrowOnTransaction;

            T result = await operation(cancellationToken);
            Exception? completionFailure =
                TransactionCompletionFailureFactory?.Invoke(TransactionExecutionCount);
            return completionFailure is not null ? throw completionFailure : result;
        }
        finally
        {
            OnTransactionCompleted?.Invoke();
        }
    }

    public Task FinalizeOperatorDocumentCleanupReservationsAsync(
        IReadOnlyCollection<string> publicIds,
        CancellationToken cancellationToken)
    {
        FinalizedOperatorDocumentCleanupPublicIds.AddRange(publicIds);
        return Task.CompletedTask;
    }

    public Task FinalizeTravelerAvatarReservationAsync(string publicId, CancellationToken cancellationToken)
    {
        FinalizedTravelerAvatarPublicIds.Add(publicId);
        return Task.CompletedTask;
    }

    public Task EnqueueTravelerAvatarCleanupAsync(string publicId, DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        EnqueuedTravelerAvatarPublicIds.Add(publicId);
        return Task.CompletedTask;
    }

    public void ClearTrackedEntities() => ChangeTracker.Clear();

    public Task<int> RevokeActiveTicketQrCodesAsync(long bookingId, DateTimeOffset revokedAtUtc,
        CancellationToken cancellationToken)
    {
        RevokedTicketQrBookingIds.Add(bookingId);
        return Task.FromResult(0);
    }

    public async Task<T> ExecuteInSerializableTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        TransactionExecutionCount++;
        IsExecutingSerializableTransaction = true;
        try
        {
            T result = await operation(cancellationToken);
            Exception? completionFailure =
                SerializableTransactionCompletionFailureFactory?.Invoke(TransactionExecutionCount);
            return completionFailure is not null ? throw completionFailure : result;
        }
        finally
        {
            IsExecutingSerializableTransaction = false;
        }
    }

    public Task<T> ExecuteWithSerializableReadsAsync<T>(
        Func<CancellationToken, Task<T>> reads,
        CancellationToken cancellationToken)
    {
        SerializableReadCount++;
        return reads(cancellationToken);
    }

    public bool IsDeadlock(Exception exception) => WalkChain<SimulatedDeadlockException>(exception);

    public bool IsSourceBookingUniqueConflict(DbUpdateException exception) =>
        WalkChain<SimulatedSourceBookingUniqueConflictException>(exception);

    public bool IsEmergencyDecisionUniqueConflict(DbUpdateException exception) =>
        WalkChain<SimulatedEmergencyDecisionUniqueConflictException>(exception);

    public bool IsRouteUniqueConflict(Exception exception) =>
        WalkChain<SimulatedRouteUniqueConflictException>(exception);

    public bool IsRouteSubmissionUniqueConflict(Exception exception) =>
        WalkChain<SimulatedRouteSubmissionUniqueConflictException>(exception);

    private static bool WalkChain<TException>(Exception exception)
        where TException : Exception
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is TException)
            {
                return true;
            }
        }

        return false;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BookingContractAcceptance>().HasKey(item => item.BookingId);
        modelBuilder.Entity<ItineraryShare>().HasKey(share => share.ShareId);
        modelBuilder.Entity<StayListing>().HasKey(listing => listing.PoiId);
        modelBuilder.Entity<TourApprovalNotice>().HasKey(notice => notice.TourId);
        modelBuilder.Entity<ProviderPoiLink>().HasKey(link => new { link.ServiceProviderId, link.PointOfInterestId });
        modelBuilder.Entity<ServiceAvailability>().HasKey(slot => new { slot.ServiceId, slot.StartsAtUtc });
        modelBuilder.Entity<ProviderPoiLink>().HasOne(link => link.Provider).WithMany(provider => provider.PoiLinks)
            .HasForeignKey(link => link.ServiceProviderId);
        modelBuilder.Entity<ProviderPoiLink>().HasOne(link => link.Poi).WithMany()
            .HasForeignKey(link => link.PointOfInterestId);
        modelBuilder.Entity<AlertDeliveryWork>().HasKey(work => work.NotificationId);
        modelBuilder.Entity<PushDeviceToken>().HasKey(device => device.Id);

        modelBuilder.Entity<TripSessionItem>()
            .HasKey(item => new { item.SessionId, item.ItineraryItemId });

        modelBuilder.Entity<VoucherApplicableTour>()
            .HasKey(mapping => new { mapping.VoucherId, mapping.TourId });

        modelBuilder.Entity<PoiOpeningHour>()
            .HasKey(hours => new { hours.PointOfInterestId, hours.DayOfWeek });

        modelBuilder.Entity<PoiOpeningBreak>()
            .HasKey(pause => new { pause.PointOfInterestId, pause.DayOfWeek });

        modelBuilder.Entity<PoiOpeningException>()
            .HasKey(exception => new { exception.PointOfInterestId, exception.Date });

        modelBuilder.Entity<SystemConfig>()
            .HasKey(config => config.ConfigKey);

        modelBuilder.Entity<PoiTag>()
            .HasKey(mapping => new
            {
                mapping.PointOfInterestId,
                mapping.TagId
            });

        modelBuilder.Entity<PoiTag>()
            .HasOne(mapping => mapping.Tag)
            .WithMany()
            .HasForeignKey(mapping => mapping.TagId);

        modelBuilder.Entity<PointOfInterest>()
            .HasMany(poi => poi.OpeningHours)
            .WithOne(hours => hours.PointOfInterest)
            .HasForeignKey(hours => hours.PointOfInterestId);

        modelBuilder.Entity<PointOfInterest>()
            .HasMany(poi => poi.PoiTags)
            .WithOne(mapping => mapping.PointOfInterest)
            .HasForeignKey(mapping => mapping.PointOfInterestId);

        modelBuilder.Entity<OperatorProfile>()
            .HasKey(profile => profile.UserId);

        modelBuilder.Entity<TravelerProfile>()
            .HasKey(profile => profile.UserId);

        modelBuilder.Entity<OperatorProfile>()
            .HasOne(profile => profile.User)
            .WithOne()
            .HasForeignKey<OperatorProfile>(profile => profile.UserId);

        // Mirrors TourConfiguration so public-visibility predicates can be exercised without SQL Server.
        modelBuilder.Entity<Tour>()
            .HasOne(tour => tour.OperatorProfile)
            .WithMany()
            .HasForeignKey(tour => tour.OperatorUserId);

        // Mirrors TourConfiguration: a removed schedule is never deleted by cascade/orphan rules, so a
        // handler must Remove it explicitly (TM-82 amendment 1 — the production approve 500).
        modelBuilder.Entity<Tour>()
            .HasMany(tour => tour.Schedules)
            .WithOne(schedule => schedule.Tour)
            .HasForeignKey(schedule => schedule.TourId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<OperatorProfile>()
            .HasOne(profile => profile.Reviewer)
            .WithMany()
            .HasForeignKey(profile => profile.ReviewedBy);

        modelBuilder.Entity<OperatorProfile>()
            .HasMany(profile => profile.Documents)
            .WithOne(document => document.OperatorProfile)
            .HasForeignKey(document => document.OperatorUserId);

        modelBuilder.Entity<Notification>()
            .HasOne(notification => notification.User)
            .WithMany()
            .HasForeignKey(notification => notification.UserId);

        modelBuilder.Entity<AuditLog>()
            .HasOne(audit => audit.ActorUser)
            .WithMany()
            .HasForeignKey(audit => audit.ActorUserId);

        modelBuilder.Entity<Message>()
            .HasKey(message => message.MessageCode);

        modelBuilder.Entity<CommercialService>()
            .HasOne(service => service.Provider)
            .WithMany()
            .HasForeignKey(service => service.ProviderId);

        modelBuilder.Entity<GroupMember>()
            .HasKey(member => new { member.GroupId, member.UserId });

        modelBuilder.Entity<GroupMember>()
            .HasOne(m => m.TravelGroup)
            .WithMany(g => g.GroupMembers)
            .HasForeignKey(m => m.GroupId);

        modelBuilder.Entity<TravelGroup>()
            .Navigation(g => g.GroupMembers)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        modelBuilder.Entity<TravelGroup>()
            .Navigation(g => g.GroupInvitations)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        modelBuilder.Entity<GroupInvitation>()
            .HasOne(i => i.TravelGroup)
            .WithMany(g => g.GroupInvitations)
            .HasForeignKey(i => i.GroupId);

        modelBuilder.Entity<GroupJoinOperation>()
            .HasOne(op => op.TravelGroup)
            .WithMany()
            .HasForeignKey(op => op.GroupId);

        modelBuilder.Entity<GroupJoinOperation>()
            .HasOne(op => op.Invitation)
            .WithMany()
            .HasForeignKey(op => op.InvitationId);

        modelBuilder.Entity<TourDestination>()
            .HasKey(link => new { link.TourId, link.DestinationId });

        modelBuilder.ApplyConfiguration(new TripMate.Infrastructure.Persistence.Configurations.ChatGroupConfiguration());
        modelBuilder.ApplyConfiguration(new TripMate.Infrastructure.Persistence.Configurations.ChatGroupMemberConfiguration());
        modelBuilder.ApplyConfiguration(new TripMate.Infrastructure.Persistence.Configurations.ChatGroupMessageConfiguration());
        modelBuilder.ApplyConfiguration(new TripMate.Infrastructure.Persistence.Configurations.DirectConversationConfiguration());
        modelBuilder.ApplyConfiguration(new TripMate.Infrastructure.Persistence.Configurations.DirectMessageConfiguration());
        modelBuilder.ApplyConfiguration(new TripMate.Infrastructure.Persistence.Configurations.GroupMessageConfiguration());
        modelBuilder.ApplyConfiguration(new TripMate.Infrastructure.Persistence.Configurations.GroupMessageEditOperationConfiguration());
        modelBuilder.ApplyConfiguration(new TripMate.Infrastructure.Persistence.Configurations.BookingParticipantCheckInConfiguration());
        modelBuilder.ApplyConfiguration(new TripMate.Infrastructure.Persistence.Configurations.ItineraryPreTripCheckConfiguration());
        modelBuilder.ApplyConfiguration(new TripMate.Infrastructure.Persistence.Configurations.PoiGuideRevisionConfiguration());
        modelBuilder.ApplyConfiguration(new TripMate.Infrastructure.Persistence.Configurations.PoiGuideEvidenceConfiguration());
        modelBuilder.Entity<PoiGuideRevision>().Property(r => r.RowVersion).ValueGeneratedNever();
        base.OnModelCreating(modelBuilder);
    }

    public static TestDbContext Create() => Create(Guid.NewGuid().ToString());

    /// <summary>
    /// Shares one in-memory store across multiple TestDbContext instances (same databaseName),
    /// so a test can simulate two workers racing the same row with independent tracked graphs â€”
    /// a single context's own change tracker cannot reproduce that race against itself.
    /// </summary>
    public static TestDbContext Create(string databaseName)
    {
        var options =
            new DbContextOptionsBuilder<TestDbContext>()
                .UseInMemoryDatabase(databaseName)
                .Options;

        return new TestDbContext(options);
    }
}
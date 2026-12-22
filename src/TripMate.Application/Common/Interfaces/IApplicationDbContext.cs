using Microsoft.EntityFrameworkCore;

using TripMate.Domain.Entities;

namespace TripMate.Application.Common.Interfaces;

public interface IApplicationDbContext
{
    DbSet<ComplaintStaffReviewEvent> ComplaintStaffReviewEvents =>
        throw new NotSupportedException("Complaint Staff review is unavailable in this context.");

    DbSet<ItineraryShare> ItineraryShares { get; }

    DbSet<ConversationLocationSession> ConversationLocationSessions =>
        throw new NotSupportedException("Conversation location sessions are unavailable in this context.");

    DbSet<LocationShare> LocationShares =>
        throw new NotSupportedException("Location shares are unavailable in this context.");

    /// <summary>Commits only a successful Result; failed sends must not leave a partial share/message.</summary>
    Task<TripMate.Application.Common.Models.Result<T>> ExecuteInSerializableResultTransactionAsync<T>(
        Func<CancellationToken, Task<TripMate.Application.Common.Models.Result<T>>> operation,
        CancellationToken cancellationToken) => throw new NotSupportedException("A transaction with rollback on failed Result is required.");

    DbSet<ChatGroupLeaveOperation> ChatGroupLeaveOperations => throw new NotSupportedException("Chat leave receipts are unavailable.");
    bool HasActiveTransaction => false;
    Task AcquireChatGroupLockAsync(long groupId, CancellationToken ct) => throw new NotSupportedException("Chat group transaction locking is required.");

    /// <summary>Takes an UPDLOCK/HOLDLOCK on the given Booking row for the lifetime of the
    /// current transaction, so a concurrent writer of the same row (e.g. a payment webhook)
    /// cannot commit a conflicting change until this transaction finishes — closes the gap where
    /// a plain re-read inside a SERIALIZABLE transaction still lets two non-conflicting writers
    /// (one that only reads+inserts elsewhere, one that updates the Booking) both commit.</summary>
    Task AcquireBookingLockAsync(long bookingId, CancellationToken ct) => throw new NotSupportedException("Booking transaction locking is required.");

    /// <summary>Refreshes an already-tracked Booking's property values from the database. A plain
    /// re-query for the same id returns the same tracked instance via EF Core's identity
    /// resolution without updating its properties — this is required to actually observe a
    /// concurrent writer's committed change on an entity this context already tracks.</summary>
    Task ReloadBookingAsync(Booking booking, CancellationToken ct) => throw new NotSupportedException("Booking reload is required.");

    DbSet<ChatGroup> ChatGroups { get; }
    DbSet<ChatGroupMember> ChatGroupMembers { get; }
    DbSet<ChatGroupMessage> ChatGroupMessages { get; }

    DbSet<Friendship> Friendships { get; }

    bool IsFriendshipPairUniqueConflict(DbUpdateException exception) => false;

    DbSet<DirectConversation> DirectConversations { get; }

    DbSet<DirectMessage> DirectMessages { get; }


    DbSet<OperatorContract> OperatorContracts =>
        throw new NotSupportedException("Operator contracts are unavailable in this context.");
    DbSet<OperatorContractSigningChallenge> OperatorContractSigningChallenges =>
        throw new NotSupportedException("Contract challenges are unavailable in this context.");
    DbSet<OperatorContractLegacyExemption> OperatorContractLegacyExemptions =>
        throw new NotSupportedException("Contract legacy exemptions are unavailable in this context.");

    bool IsOperatorContractUniqueConflict(Exception exception) => false;

    Task LockOperatorContractChallengeAsync(Guid challengeId, CancellationToken cancellationToken) => Task.CompletedTask;

    DbSet<OperatorContractTemplate> OperatorContractTemplates =>
        throw new NotSupportedException("Contract templates are unavailable in this context.");

    DbSet<ContractTemplatePublicationHead> ContractTemplatePublicationHeads =>
        throw new NotSupportedException("Contract publication heads are unavailable in this context.");

    DbSet<ContractTemplateRenderJob> ContractTemplateRenderJobs =>
        throw new NotSupportedException("Contract render jobs are unavailable in this context.");

    DbSet<User> Users { get; }

    DbSet<TravelerProfile> TravelerProfiles { get; }

    DbSet<RefreshToken> RefreshTokens { get; }

    DbSet<UserUnlockOperation> UserUnlockOperations { get; }

    DbSet<PoiCategory> PoiCategories { get; }
    DbSet<PoiGuideRevision> PoiGuideRevisions { get; }
    DbSet<PoiGuideEvidence> PoiGuideEvidence { get; }

    DbSet<PointOfInterest> PointsOfInterest { get; }
    DbSet<StayListing> StayListings => throw new NotSupportedException();
    DbSet<StayInquiry> StayInquiries => throw new NotSupportedException();
    DbSet<StayOwnershipClaim> StayOwnershipClaims => throw new NotSupportedException();

    DbSet<RouteSegment> RouteSegments { get; }

    DbSet<PoiOpeningHour> PoiOpeningHours { get; }
    DbSet<PoiOpeningBreak> PoiOpeningBreaks { get; }
    DbSet<PoiOpeningException> PoiOpeningExceptions { get; }

    DbSet<Tag> Tags { get; }

    DbSet<PoiTag> PoiTags { get; }

    DbSet<OperatorProfile> OperatorProfiles { get; }

    DbSet<OperatorDocument> OperatorDocuments { get; }

    DbSet<Tour> Tours { get; }
    DbSet<TourContractVersion> TourContractVersions { get; }
    DbSet<BookingContractAcceptance> BookingContractAcceptances { get; }

    DbSet<TourCategory> TourCategories =>
        throw new NotSupportedException("Tour taxonomy is unavailable in this context.");

    DbSet<TourSchedule> TourSchedules { get; }

    DbSet<TourItineraryItem> TourItineraryItems { get; }

    DbSet<TourPackageCreateOperation> TourPackageCreateOperations =>
        throw new NotSupportedException("Tour package idempotency is unavailable in this context.");

    DbSet<TourDepartureCreateOperation> TourDepartureCreateOperations =>
        throw new NotSupportedException("Tour departure idempotency is unavailable in this context.");
    DbSet<TourPendingChangeSet> TourPendingChangeSets =>
        throw new NotSupportedException("Tour pending change sets are unavailable in this context.");

    DbSet<CancellationPolicyTemplate> CancellationPolicyTemplates =>
        throw new NotSupportedException("Cancellation policies are unavailable in this context.");

    DbSet<TourCancellationPolicyRule> TourCancellationPolicyRules =>
        throw new NotSupportedException("Tour cancellation rules are unavailable in this context.");

    DbSet<Destination> Destinations { get; }

    DbSet<TourDestination> TourDestinations { get; }

    DbSet<TourMedia> TourMedia { get; }

    DbSet<TourMediaUploadOperation> TourMediaUploadOperations { get; }

    DbSet<TourMediaCleanupOutboxItem> TourMediaCleanupOutbox { get; }

    DbSet<TourMarketPriceReference> TourMarketPriceReferences =>
        throw new NotSupportedException("Tour market price references are unavailable in this context.");

    DbSet<TourSearchIndexOutboxItem> TourSearchIndexOutbox =>
        throw new NotSupportedException("Tour search index outbox is unavailable in this context.");

    void EnqueueTourSearchIndexSync(long tourId, DateTimeOffset requestedAtUtc)
    {
    }

    bool SupportsSqlServerCollation => false;

    DbSet<TourSearchRequest> TourSearchRequests =>
        throw new NotSupportedException("Tour recommendation snapshots are unavailable in this context.");

    DbSet<TourRecommendationLog> TourRecommendationLogs =>
        throw new NotSupportedException("Tour recommendation logs are unavailable in this context.");

    DbSet<AuditLog> AuditLogs { get; }

    DbSet<Notification> Notifications { get; }
    DbSet<TourApprovalNotice> TourApprovalNotices { get; }
    DbSet<TourRejectionNotice> TourRejectionNotices { get; }

    DbSet<PushDeviceToken> PushDeviceTokens =>
        throw new NotSupportedException("Push device tokens are unavailable in this context.");

    DbSet<PoiPhoto> PoiPhotos { get; }

    DbSet<Review> Reviews { get; }

    DbSet<TripReview> TripReviews { get; }

    DbSet<TripReviewMedia> TripReviewMedia { get; }

    DbSet<Message> Messages { get; }

    DbSet<ServiceProvider> ServiceProviders { get; }

    DbSet<ProviderPoiLink> ProviderPoiLinks =>
        throw new NotSupportedException("Provider POI ownership is unavailable in this context.");

    DbSet<CommercialService> CommercialServices { get; }
    DbSet<ServiceAvailability> ServiceAvailability { get; }

    DbSet<ServiceBooking> ServiceBookings { get; }

    DbSet<ServiceCommissionStatement> ServiceCommissionStatements { get; }

    // TM-231 (plan B4): payOS attempts and hotel-inquiry offers.
    DbSet<ServicePaymentAttempt> ServicePaymentAttempts =>
        throw new NotSupportedException("Service payment attempts are unavailable in this context.");

    DbSet<ServiceOffer> ServiceOffers =>
        throw new NotSupportedException("Service offers are unavailable in this context.");

    DbSet<ServiceProviderRequestOperation> ServiceProviderRequestOperations =>
        throw new NotSupportedException("Service request operations are unavailable in this context.");

    DbSet<ClosedStatisticalPeriod> ClosedStatisticalPeriods { get; }

    DbSet<StatisticalReportSnapshot> StatisticalReportSnapshots { get; }

    DbSet<StatisticalReportExportOperation> StatisticalReportExportOperations { get; }

    DbSet<Voucher> Vouchers { get; }

    DbSet<Booking> Bookings { get; }

    DbSet<BookingParticipant> BookingParticipants { get; }

    DbSet<VoucherRedemption> VoucherRedemptions { get; }

    DbSet<TourBookingCreateOperation> TourBookingCreateOperations { get; }

    DbSet<PaymentTransaction> PaymentTransactions { get; }

    DbSet<Refund> Refunds { get; }
    DbSet<PostTripComplaint> PostTripComplaints => throw new NotSupportedException("Post-trip complaints are unavailable in this context.");
    DbSet<ComplaintEvidence> ComplaintEvidence => throw new NotSupportedException("Complaint evidence is unavailable in this context.");
    DbSet<PostTripComplaintSubmissionOperation> PostTripComplaintSubmissionOperations => throw new NotSupportedException("Post-trip complaint idempotency is unavailable in this context.");
    DbSet<PostTripComplaintEvidenceAmendmentOperation> PostTripComplaintEvidenceAmendmentOperations => throw new NotSupportedException("Post-trip complaint evidence amendment idempotency is unavailable in this context.");
    DbSet<PostTripComplaintResponseOperation> PostTripComplaintResponseOperations => throw new NotSupportedException("Post-trip complaint response idempotency is unavailable in this context.");
    DbSet<PostTripComplaintNegotiationEvent> PostTripComplaintNegotiationEvents => throw new NotSupportedException("Post-trip complaint negotiation history is unavailable in this context.");

    DbSet<EmergencyTourCancellationOperation> EmergencyTourCancellationOperations =>
        throw new NotSupportedException("Emergency tour cancellation is unavailable in this context.");

    DbSet<RefundManualCompletionOperation> RefundManualCompletionOperations =>
        throw new NotSupportedException("Manual refund completion idempotency is unavailable in this context.");

    DbSet<RevenueExport> RevenueExports { get; }

    DbSet<Ticket> Tickets => throw new NotSupportedException("Tickets are unavailable in this context.");

    DbSet<TicketQrCode> TicketQrCodes =>
        throw new NotSupportedException("Ticket QR codes are unavailable in this context.");

    DbSet<CheckInLog> CheckInLogs =>
        throw new NotSupportedException("Check-in logs are unavailable in this context.");

    DbSet<BookingParticipantCheckIn> BookingParticipantCheckIns =>
        throw new NotSupportedException("Booking participant check-ins are unavailable in this context.");

    DbSet<ItineraryPreTripCheck> ItineraryPreTripChecks =>
        throw new NotSupportedException("Pre-trip checks are unavailable in this context.");

    DbSet<BookingCancellationOperation> BookingCancellationOperations =>
        throw new NotSupportedException("Booking cancellation operations are unavailable in this context.");

    Task<int> RevokeActiveTicketQrCodesAsync(long bookingId, DateTimeOffset revokedAtUtc,
        CancellationToken cancellationToken) => throw new NotSupportedException("Ticket QR revocation is unavailable in this context.");

    DbSet<TravelGroup> TravelGroups { get; }

    DbSet<GroupMember> GroupMembers { get; }
    DbSet<GroupLocation> GroupLocations { get; }

    DbSet<GroupMessage> GroupMessages { get; }

    DbSet<GroupMessageEditOperation> GroupMessageEditOperations { get; }

    DbSet<GroupMessageReadReceipt> GroupMessageReadReceipts { get; }

    DbSet<GroupRollCallCheckin> GroupRollCallCheckins { get; }

    DbSet<GroupSplitBillPayment> GroupSplitBillPayments { get; }

    DbSet<GroupPollVote> GroupPollVotes { get; }

    DbSet<Itinerary> Itineraries { get; }

    DbSet<ItineraryItem> ItineraryItems { get; }

    DbSet<SchedulingRequest> SchedulingRequests { get; }

    DbSet<Trip> Trips => throw new NotSupportedException("Trips are unavailable in this context.");

    DbSet<RecommendationBehaviorEvent> RecommendationBehaviorEvents =>
        throw new NotSupportedException("Recommendation behavior events are unavailable in this context.");

    DbSet<PoiFavorite> PoiFavorites =>
        throw new NotSupportedException("POI favorites are unavailable in this context.");

    DbSet<PoiVisitedMark> PoiVisitedMarks =>
        throw new NotSupportedException("POI visited marks are unavailable in this context.");

    DbSet<TravelGroupCreationRequest> TravelGroupCreationRequests { get; }

    DbSet<GroupInvitation> GroupInvitations { get; }

    DbSet<GroupInvitationOperation> GroupInvitationOperations { get; }

    DbSet<GroupJoinOperation> GroupJoinOperations { get; }

    DbSet<GroupLeaveOperation> GroupLeaveOperations =>
        throw new NotSupportedException("Group leave operations are unavailable in this context.");

    DbSet<GroupMemberRemovalOperation> GroupMemberRemovalOperations =>
        throw new NotSupportedException("Group member removal operations are unavailable in this context.");

    DbSet<ItineraryVersionOperation> ItineraryVersionOperations { get; }

    DbSet<SystemConfig> SystemConfigs { get; }

    DbSet<LandingContentVersion> LandingContentVersions { get; }

    DbSet<TripSession> TripSessions { get; }

    DbSet<TripSessionItem> TripSessionItems =>
        throw new NotSupportedException("Trip session items are unavailable in this context.");

    DbSet<Incident> Incidents { get; }

    DbSet<AlertDeliveryWork> AlertDeliveryWork =>
        throw new NotSupportedException("Alert delivery work is unavailable in this context.");

    DbSet<TripStateHistory> TripStateHistories { get; }

    DbSet<TripLocationLog> TripLocationLogs { get; }

    DbSet<OfflineSyncBatch> OfflineSyncBatches { get; }

    DbSet<OfflineSyncItem> OfflineSyncItems { get; }

    DbSet<WeatherEvent> WeatherEvents { get; }

    DbSet<WeatherAlertInboxItem> WeatherAlertInboxItems { get; }


    DbSet<WeatherSafetyReview> WeatherSafetyReviews { get; }

    DbSet<WeatherLocationMapping> WeatherLocationMappings { get; }

    DbSet<ReroutingEvent> ReroutingEvents { get; }

    DbSet<PayoutAdjustment> PayoutAdjustments { get; }

    // DAILY-PAYOUT-TRANSFER (Task 2)
    DbSet<PayoutRun> PayoutRuns { get; }

    DbSet<PayoutBatch> PayoutBatches { get; }

    DbSet<PayoutSettlement> PayoutSettlements { get; }

    DbSet<PayoutSettlementAttempt> PayoutSettlementAttempts { get; }

    DbSet<TourOperatorDebt> TourOperatorDebts { get; }


    DbSet<PayoutReconciliationItem> PayoutReconciliationItems { get; }

    // Direct Operator Payment (Phase 1 Task 5)
    DbSet<OperatorPaymentChannel> OperatorPaymentChannels { get; }
    DbSet<OperatorPaymentMerchantClaim> OperatorPaymentMerchantClaims { get; }
    DbSet<TravelerRefundAccount> TravelerRefundAccounts { get; }
    bool IsPaymentMerchantUniqueConflict(DbUpdateException exception) => false;

    // Direct Operator Refund (Phase 3 Tasks 11–13)
    DbSet<DirectRefundCase> DirectRefundCases =>
        throw new NotSupportedException("Direct refund cases are unavailable in this context.");
    DbSet<DirectRefundTransfer> DirectRefundTransfers =>
        throw new NotSupportedException("Direct refund transfers are unavailable in this context.");
    DbSet<DirectRefundEvidence> DirectRefundEvidences =>
        throw new NotSupportedException("Direct refund evidences are unavailable in this context.");
    DbSet<DirectCommissionStatement> DirectCommissionStatements =>
        throw new NotSupportedException("Direct commission statements are unavailable in this context.");
    DbSet<DirectCommissionCalculation> DirectCommissionCalculations =>
        throw new NotSupportedException("Direct commission calculations are unavailable in this context.");
    DbSet<DirectCommissionLedgerEntry> DirectCommissionLedgerEntries =>
        throw new NotSupportedException("Direct commission ledger is unavailable in this context.");
    Task LockDirectCommissionIssuerAsync(long tourOperatorUserId, CancellationToken cancellationToken) => Task.CompletedTask;
    DbSet<CommissionPaymentAttempt> CommissionPaymentAttempts =>
        throw new NotSupportedException("Commission payment attempts are unavailable in this context.");

    Task<int> SaveChangesAsync(CancellationToken cancellationToken);

    Task<int> RevokeRefreshTokenAsync(
        string tokenHash,
        DateTimeOffset revokedAtUtc,
        CancellationToken cancellationToken);

    /// <summary>BR-175: revokes every still-active refresh token belonging to a user, used when
    /// their account is locked (DAILY-PAYOUT-TRANSFER spec v6, BR-189, PD-9A) — unlike
    /// <see cref="RevokeRefreshTokenAsync"/>, this is not limited to one token hash.</summary>
    Task<int> RevokeAllRefreshTokensForUserAsync(
        long userId,
        DateTimeOffset revokedAtUtc,
        CancellationToken cancellationToken);

    /// <summary>SRS BR-11: atomically counts one wrong-password sign-in. The attempt that reaches
    /// <paramref name="maxAttempts"/> sets the lockout to <paramref name="lockoutEndUtc"/> and
    /// restarts the counter. Returns the persisted lockout end after the update.</summary>
    Task<DateTimeOffset?> RecordFailedLoginAsync(
        long userId,
        int maxAttempts,
        DateTimeOffset lockoutEndUtc,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("Atomic failed-login counting is required.");

    Task<int> DeleteSignOutAuditEventsBeforeAsync(
        DateTimeOffset cutoffUtc,
        CancellationToken cancellationToken);

    /// <summary>
    /// Resets all tracked entities so a failed save can be retried cleanly (e.g. the UC-04
    /// BR-02 race recovery must clear the failed Added entries before re-loading and adopting
    /// the concurrent winner's account).
    /// </summary>
    void ClearTrackedEntities();

    /// <summary>
    /// Forces the tracked session row to participate in the next optimistic-concurrency save even
    /// when a non-terminal progress update only changes a child snapshot row.
    /// </summary>
    void MarkTripSessionProgressForConcurrencyCheck(TripSession session)
    {
    }

    /// <summary>Serializes submission before any authorization or readiness reads in the transaction.</summary>
    Task AcquireTourSubmissionLockAsync(long tourId, CancellationToken cancellationToken) => Task.CompletedTask;

    Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken);

    Task<T> ExecuteInSerializableTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken);

    /// <summary>
    /// Runs authorization reads inside the caller's open transaction with SERIALIZABLE locking.
    /// The key-range locks they take are held until that transaction ends, so a concurrent writer
    /// of the rows read (for example a group-membership revocation) commits either before the
    /// reads see it or after the caller commits. Statements after the reads return to the
    /// transaction's own isolation level, so row-version checks elsewhere stay optimistic.
    /// </summary>
    Task<T> ExecuteWithSerializableReadsAsync<T>(
        Func<CancellationToken, Task<T>> reads,
        CancellationToken cancellationToken) => reads(cancellationToken);

    /// <summary>
    /// True when the exception, or one of its inner exceptions, reports that the transaction was
    /// chosen as a deadlock victim. The transaction is rolled back and can be retried.
    /// </summary>
    bool IsDeadlock(Exception exception) => false;

    /// <summary>
    /// UC-70: true when the save lost the race on the per-Traveler client record key or the batch id of the offline
    /// sync inbox. The attempt is re-run and answers the winner's rows instead of inserting them again.
    /// </summary>
    bool IsOfflineSyncUniqueConflict(DbUpdateException exception) => false;

    bool IsCommissionReceiptReferenceConflict(DbUpdateException exception) => false;

    /// <summary>
    /// True when the exception, or one of its inner exceptions, is the SQL Server unique-index
    /// violation (2601/2627) on Itineraries.source_booking_id — meaning a concurrent payment
    /// completion already materialized that booking's itinerary and the caller may replay.
    /// </summary>
    bool IsSourceBookingUniqueConflict(DbUpdateException exception) => false;

    /// <summary>
    /// True when the exception is the SQL Server unique violation (2601/2627) on the UC-70 decision
    /// table: one decision per departure, or one per Operator command id. A concurrent winner has
    /// committed, so re-running the command replays it or reports the departure as terminal.
    /// </summary>
    bool IsEmergencyDecisionUniqueConflict(DbUpdateException exception) => false;

    /// <summary>
    /// True when the exception is the SQL Server unique violation (2601/2627) on trip.PreTripChecks'
    /// (chain_key, local_date) index (TM-234): another job instance already checked that chain for that date.
    /// </summary>
    bool IsPreTripCheckUniqueConflict(DbUpdateException exception) => false;

    /// <summary>
    /// True for a SQL Server unique violation on a contract publication invariant.
    /// Deadlocks remain retryable through IsDeadlock rather than business conflicts.
    /// </summary>
    bool IsContractTemplatePublicationConflict(Exception exception) => false;

    /// <summary>
    /// True when the exception, or one of its inner exceptions, is the SQL Server unique-index
    /// violation (2601/2627) on catalog.RouteSegments' (from_poi_id, to_poi_id, transport_mode)
    /// constraint — meaning a concurrent request already created the same route and this one lost
    /// the race the pre-check (AnyAsync) could not atomically prevent. Maps to DuplicateRoute (409),
    /// not the generic persistence-unavailable (503) path.
    /// </summary>
    bool IsRouteUniqueConflict(Exception exception) => false;

    /// <summary>
    /// True when the exception, or one of its inner exceptions, is the SQL Server unique-index
    /// violation (2601/2627) on catalog.RouteSegments' (created_by, idempotency_key) constraint.
    /// Maps to DuplicateSubmission (409), not the generic persistence-unavailable (503) path.
    /// </summary>
    bool IsRouteSubmissionUniqueConflict(Exception exception) => false;

    /// <summary>
    /// Removes durable document-cleanup reservations while the caller's database transaction
    /// is still open. SQL Server implementations serialize this operation with the cleanup
    /// worker by public ID, so a committed document can never reference an asset the worker
    /// is deleting.
    /// </summary>
    Task FinalizeOperatorDocumentCleanupReservationsAsync(
        IReadOnlyCollection<string> publicIds,
        CancellationToken cancellationToken) => Task.CompletedTask;

    Task FinalizeTravelerAvatarReservationAsync(string publicId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Avatar reservation finalization is unavailable.");

    Task EnqueueTravelerAvatarCleanupAsync(string publicId, DateTimeOffset nowUtc,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("Avatar cleanup enqueue is unavailable.");
}
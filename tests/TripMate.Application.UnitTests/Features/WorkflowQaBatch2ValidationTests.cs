using FluentAssertions;

using TripMate.Application.Features.Admin.AuditLogs.GetList;
using TripMate.Application.Features.Bookings.Cancel;
using TripMate.Application.Features.Bookings.Common;
using TripMate.Application.Features.Bookings.Refunds;
using TripMate.Application.Features.Complaints.PartialRefundProposals;
using TripMate.Application.Features.Operator.CheckIn.Scan;
using TripMate.Application.Features.Operator.PostTripComplaints.Queries;
using TripMate.Application.Features.Operator.Revenue.Common;
using TripMate.Application.Features.Operator.Revenue.GetReport;
using TripMate.Application.Features.Payouts.DailySettlement;
using TripMate.Application.Features.Payouts.DailySettlement.Admin;
using TripMate.Application.Features.Providers.CommissionStatements;
using TripMate.Application.Features.Traveler.PostTripComplaints.Submit;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features;

public sealed class WorkflowQaBatch2ValidationTests
{
    [Fact]
    public void SubmitPostTripComplaintValidator_NullEvidence_ReturnsInvalidWithoutThrowing()
    {
        var validator = new SubmitPostTripComplaintCommandValidator();
        var command = new SubmitPostTripComplaintCommand(
            BookingId: 1,
            IdempotencyKey: Guid.NewGuid(),
            ReasonCategory: Enum.GetValues<PostTripComplaintReasonCategory>()[0],
            ReasonDetail: "Tour bus never arrived.",
            Evidence: null!);

        var result = validator.Validate(command);

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task CancelBookingHandler_EmptyIdempotencyKey_ReturnsFailure()
    {
        await using var db = TestDbContext.Create();
        var handler = new CancelBookingCommandHandler(
            db,
            new FakeCurrentUserService { UserId = 10, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider(),
            new NoOpPersistenceErrorClassifier());

        var result = await handler.Handle(
            new CancelBookingCommand(1, Guid.Empty, null, null, Confirmed: true),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(BookingCancellationErrorCodes.IdempotencyPayloadMismatch);
    }

    [Fact]
    public void CheckInTravelerValidator_RejectsHalfCoordinatesAndOverlongCodes()
    {
        var validator = new CheckInTravelerCommandValidator();

        var latOnly = new CheckInTravelerCommand(1, "QR-123", null, Latitude: 16.0m, Longitude: null);
        var lngOnly = new CheckInTravelerCommand(1, "QR-123", null, Latitude: null, Longitude: 108.0m);
        var overlongQr = new CheckInTravelerCommand(1, new string('Q', 2049), null);
        var overlongBooking = new CheckInTravelerCommand(1, null, new string('B', 65));
        var validPaired = new CheckInTravelerCommand(1, "QR-123", null, Latitude: 16.0m, Longitude: 108.0m);

        validator.Validate(latOnly).IsValid.Should().BeFalse();
        validator.Validate(lngOnly).IsValid.Should().BeFalse();
        validator.Validate(overlongQr).IsValid.Should().BeFalse();
        validator.Validate(overlongBooking).IsValid.Should().BeFalse();
        validator.Validate(validPaired).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task MarkPayoutBatchResolvedHandler_ReasonExceeding1000Chars_ReturnsResolutionReasonRequired()
    {
        await using var db = TestDbContext.Create();
        var handler = new MarkPayoutBatchResolvedCommandHandler(
            db,
            new FakeCurrentUserService { UserId = 1, Role = nameof(UserRole.Administrator) },
            new FakeDateTimeProvider());

        var result = await handler.Handle(
            new MarkPayoutBatchResolvedCommand(1, new string('r', 1001)),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(DailyPayoutErrorCodes.ResolutionReasonRequired);
    }

    [Fact]
    public async Task RespondToPartialRefundProposalHandler_NonPositiveComplaintId_ReturnsNotFound()
    {
        await using var db = TestDbContext.Create();
        var handler = new RespondToPartialRefundProposalCommandHandler(
            db,
            new UnusedProposalStore(),
            new UnusedRefundRequestCreator(),
            new FakeCurrentUserService { UserId = 5, Role = nameof(UserRole.Traveler) },
            new FakeDateTimeProvider());

        var result = await handler.Handle(
            new RespondToPartialRefundProposalCommand(0, PartialRefundDecision.Accept),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PartialRefundProposalErrorCodes.NotFound);
    }

    [Fact]
    public async Task PaginationOverflow_LargePageNumber_ReturnsEmptyItemsWithoutThrowing()
    {
        await using var db = TestDbContext.Create();
        var operatorUser = await OperatorRevenueTestFixtures.SeedApprovedOperatorAsync(db, 7);

        var refundsHandler = new GetOperatorRefundsQueryHandler(
            db, new FakeCurrentUserService { UserId = operatorUser.Id, Role = nameof(UserRole.TourOperator) });
        var refundsResult = await refundsHandler.Handle(
            new GetOperatorRefundsQuery(null, PageNumber: 100_000_000, PageSize: 100),
            CancellationToken.None);
        refundsResult.IsSuccess.Should().BeTrue();
        refundsResult.Value.Items.Should().BeEmpty();

        var complaintsHandler = new ListOperatorPostTripComplaintsQueryHandler(
            db, new FakeCurrentUserService { UserId = operatorUser.Id, Role = nameof(UserRole.TourOperator) });
        var complaintsResult = await complaintsHandler.Handle(
            new ListOperatorPostTripComplaintsQuery(null, Page: 100_000_000, PageSize: 100),
            CancellationToken.None);
        complaintsResult.IsSuccess.Should().BeTrue();
        complaintsResult.Value.Items.Should().BeEmpty();

        var auditHandler = new GetAuditLogsQueryHandler(
            db, new FakeCurrentUserService { UserId = 1, Role = nameof(UserRole.Administrator) });
        var auditResult = await auditHandler.Handle(
            new GetAuditLogsQuery(PageNumber: 100_000_000, PageSize: 100),
            CancellationToken.None);
        auditResult.IsSuccess.Should().BeTrue();
        auditResult.Value.Items.Should().BeEmpty();

        var revenueHandler = new GetOperatorRevenueReportQueryHandler(
            db,
            new FakeCurrentUserService { UserId = operatorUser.Id, Role = nameof(UserRole.TourOperator) },
            new OperatorRevenueAggregator(db));
        var revenueResult = await revenueHandler.Handle(
            new GetOperatorRevenueReportQuery(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), "monthly", null, Page: 100_000_000, PageSize: 100),
            CancellationToken.None);
        revenueResult.IsSuccess.Should().BeTrue();
        revenueResult.Value.TourDetails.Should().BeEmpty();

        var adminReconciliationHandler = new AdminReconciliationQueryHandler(db);
        var reconResult = await adminReconciliationHandler.HandleAsync(
            new GetReconciliationStatementsQuery(PageNumber: 100_000_000, PageSize: 100),
            CancellationToken.None);
        reconResult.IsSuccess.Should().BeTrue();
        reconResult.Value.Items.Should().BeEmpty();
    }

    private sealed class NoOpPersistenceErrorClassifier : IBookingCancellationPersistenceErrorClassifier
    {
        public bool IsIdempotencyKeyConflict(Microsoft.EntityFrameworkCore.DbUpdateException exception) => false;
    }

    private sealed class UnusedProposalStore : IPartialRefundProposalStore
    {
        public Task<PartialRefundProposal?> FindAsync(long complaintId, CancellationToken cancellationToken) =>
            Task.FromResult<PartialRefundProposal?>(null);

        public Task<IReadOnlyList<PartialRefundProposal>> ListOverdueAsync(DateTimeOffset asOfUtc, int maxCount, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PartialRefundProposal>>([]);

        public Task<bool> TryCloseAsync(long complaintId, PostTripComplaintStatus newStatus, DateTimeOffset respondedAtUtc, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<bool> TryCounterAsync(long complaintId, long travelerUserId, decimal requestedAmount, string reason, DateTimeOffset nowUtc, DateTimeOffset operatorDeadlineUtc, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<bool> TryDeclineFinallyAsync(long complaintId, long travelerUserId, string reason, DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private sealed class UnusedRefundRequestCreator : IComplaintRefundRequestCreator
    {
        public Task CreateForAcceptedComplaintAsync(long complaintId, long bookingId, decimal approvedAmount, DateTimeOffset createdAtUtc, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}

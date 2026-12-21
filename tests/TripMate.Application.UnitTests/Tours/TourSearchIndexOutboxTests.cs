using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Features.Admin.Tours.Review;
using TripMate.Application.Features.Operator.Profile.Update;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Tours;

public sealed class TourSearchIndexOutboxTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 5, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OutboxItem_TransitionsThroughLeaseRetryRecoveryAndCompletion()
    {
        var item = TourSearchIndexOutboxItem.Create(tourId: 42, createdAtUtc: Now, maxAttempts: 3);
        item.Status.Should().Be(TourSearchIndexSyncStatus.Pending);
        item.AttemptCount.Should().Be(0);

        var lease1 = Guid.NewGuid();
        item.BeginAttempt(lease1, Now.AddMinutes(2), Now);
        item.Status.Should().Be(TourSearchIndexSyncStatus.InProgress);
        item.AttemptCount.Should().Be(1);
        item.LeaseToken.Should().Be(lease1);

        item.ScheduleRetry("EMBEDDING_TIMEOUT", Now.AddSeconds(30), Now.AddSeconds(1));
        item.Status.Should().Be(TourSearchIndexSyncStatus.Pending);
        item.LeaseToken.Should().BeNull();
        item.LastErrorCode.Should().Be("EMBEDDING_TIMEOUT");

        var lease2 = Guid.NewGuid();
        item.BeginAttempt(lease2, Now.AddMinutes(3), Now.AddSeconds(31));
        item.AttemptCount.Should().Be(2);

        item.RecoverExpiredLease(Now.AddMinutes(4)).Should().BeTrue();
        item.Status.Should().Be(TourSearchIndexSyncStatus.Pending);

        var lease3 = Guid.NewGuid();
        item.BeginAttempt(lease3, Now.AddMinutes(6), Now.AddMinutes(4));
        item.Complete(Now.AddMinutes(4).AddSeconds(2));
        item.Status.Should().Be(TourSearchIndexSyncStatus.Completed);
        item.CompletedAtUtc.Should().Be(Now.AddMinutes(4).AddSeconds(2));
    }

    [Fact]
    public void OutboxItem_ExhaustsWhenExpiredLeaseHasNoRemainingAttempts()
    {
        var item = TourSearchIndexOutboxItem.Create(tourId: 99, createdAtUtc: Now, maxAttempts: 1);
        item.BeginAttempt(Guid.NewGuid(), Now.AddMinutes(1), Now);

        item.RecoverExpiredLease(Now.AddMinutes(2)).Should().BeFalse();
        item.Status.Should().Be(TourSearchIndexSyncStatus.Exhausted);
        item.LastErrorCode.Should().Be("TOUR_SEARCH_SYNC_LEASE_EXPIRED");
        item.CompletedAtUtc.Should().Be(Now.AddMinutes(2));
    }

    [Fact]
    public async Task ApproveAndUnpublish_EnqueueOutboxItemsInSameUnitOfWork()
    {
        await using var db = TestDbContext.Create();
        var staff = new User { Id = 1, Email = "staff@tripmate.test", FullName = "Staff", Role = UserRole.Staff, Status = AccountStatus.Active };
        var opUser = new User { Id = 2, Email = "op@tripmate.test", FullName = "Op", Role = UserRole.TourOperator, Status = AccountStatus.Active };
        var opProfile = new OperatorProfile { UserId = 2, User = opUser, CompanyName = "Biển Xanh", ApprovalStatus = OperatorApprovalStatus.Approved };
        var policy = CancellationPolicyTemplate.Create("Standard", "Desc", Now, [CancellationPolicyTemplateRule.Create(3, 50m)]);
        var schedule = TourSchedule.Create(Now.AddDays(5), Now.AddDays(6), "Gate", 10, Now);
        var itinerary = TourItineraryItem.Create(1, 1, 10, new TimeOnly(9, 0), 60, null);
        var tour = Tour.CreateDraft(2, null, "Khám phá Hội An", "Mô tả tour", 1_000_000m, 1, [1], "Hội An", policy, [itinerary], [schedule], Now);
        tour.SubmitForReview(Now);
        db.Users.AddRange(staff, opUser);
        db.OperatorProfiles.Add(opProfile);
        db.CancellationPolicyTemplates.Add(policy);
        db.Tours.Add(tour);
        await db.SaveChangesAsync(CancellationToken.None);

        var currentUser = new FakeCurrentUserService { UserId = 1, Role = nameof(UserRole.Staff) };
        var clock = new FakeDateTimeProvider { UtcNow = Now.AddMinutes(1) };

        var approveHandler = new ApproveTourCommandHandler(db, currentUser, clock);
        var approveResult = await approveHandler.Handle(
            new ApproveTourCommand(tour.Id, new TourReviewChecklistDto(true, true, true, true, true), "OK"),
            CancellationToken.None);
        approveResult.IsSuccess.Should().BeTrue();

        var queuedAfterApprove = await db.TourSearchIndexOutbox.Where(x => x.TourId == tour.Id).ToListAsync();
        queuedAfterApprove.Should().HaveCount(1);
        queuedAfterApprove[0].Status.Should().Be(TourSearchIndexSyncStatus.Pending);

        var unpublishHandler = new UnpublishTourCommandHandler(db, currentUser, new FakeDateTimeProvider { UtcNow = Now.AddMinutes(2) });
        var unpublishResult = await unpublishHandler.Handle(new UnpublishTourCommand(tour.Id), CancellationToken.None);
        unpublishResult.IsSuccess.Should().BeTrue();

        var queuedAfterUnpublish = await db.TourSearchIndexOutbox.Where(x => x.TourId == tour.Id).ToListAsync();
        queuedAfterUnpublish.Should().HaveCount(2);
    }

    [Fact]
    public async Task UpdateOperatorCompanyName_EnqueuesAllLiveToursOfOperator()
    {
        await using var db = TestDbContext.Create();
        var opUser = new User { Id = 20, Email = "op20@tripmate.test", FullName = "Op20", Role = UserRole.TourOperator, Status = AccountStatus.Active };
        var opProfile = new OperatorProfile
        {
            UserId = 20,
            User = opUser,
            CompanyName = "Old Travel Co",
            TaxCode = "0312345678",
            BusinessLicenseNo = "LIC-20",
            ApprovalStatus = OperatorApprovalStatus.Approved,
        };
        var policy = CancellationPolicyTemplate.Create("Standard", "Desc", Now, [CancellationPolicyTemplateRule.Create(3, 50m)]);
        var liveTour = Tour.CreateDraft(20, null, "Live Tour", "Desc", 1_000_000m, 1, [1], "Huế", policy,
            [TourItineraryItem.Create(1, 1, 10, new TimeOnly(9, 0), 60, null)],
            [TourSchedule.Create(Now.AddDays(5), Now.AddDays(6), "Gate", 10, Now)], Now);
        liveTour.SubmitForReview(Now);
        liveTour.Approve(1, Now, Now);
        var draftTour = Tour.CreateDraft(20, null, "Draft Tour", "Desc", 1_000_000m, 1, [1], "Huế", policy,
            [TourItineraryItem.Create(1, 1, 10, new TimeOnly(9, 0), 60, null)],
            [TourSchedule.Create(Now.AddDays(5), Now.AddDays(6), "Gate", 10, Now)], Now);

        db.Users.Add(opUser);
        db.OperatorProfiles.Add(opProfile);
        db.CancellationPolicyTemplates.Add(policy);
        db.Tours.AddRange(liveTour, draftTour);
        await db.SaveChangesAsync(CancellationToken.None);

        var handler = new UpdateOperatorProfileCommandHandler(
            db,
            new FakeCurrentUserService { UserId = 20, Role = nameof(UserRole.TourOperator) },
            new FakeDateTimeProvider { UtcNow = Now.AddMinutes(5) },
            new FakeOperatorLogoStorage(),
            NullLogger<UpdateOperatorProfileCommandHandler>.Instance);

        var result = await handler.Handle(
            new UpdateOperatorProfileCommand("New Travel Co", "Desc", "Addr", "0905123456", "hi@new.vn", "https://new.vn", null, null, false),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var queued = await db.TourSearchIndexOutbox.Select(x => x.TourId).ToListAsync();
        queued.Should().Equal(liveTour.Id);
    }
}
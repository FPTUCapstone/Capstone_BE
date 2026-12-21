using FluentAssertions;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Admin.OperatorPaymentChannels.List;
using TripMate.Application.Features.Admin.Tours.Review.PendingChangesQueue;
using TripMate.Application.Features.Complaints.StaffReview;
using TripMate.Application.Features.Coupons.List;
using TripMate.Application.Features.Operator.Revenue.Exports.GetHistory;
using TripMate.Application.Features.Operator.Tours.Create;
using TripMate.Application.Features.Operator.Tours.List;
using TripMate.Application.Features.Payouts.DailySettlement;
using TripMate.Application.Features.Payouts.DailySettlement.Reads;
using TripMate.Application.Features.Providers.CommissionStatements;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Application.Features.TravelGroups.Chat.GetGroupMessages;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features.Common;

public sealed class PaginationHardeningTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(1, 20, true, 0)]
    [InlineData(2, 20, true, 20)]
    [InlineData(0, 20, false, 0)]
    [InlineData(1, 0, false, 0)]
    [InlineData(50_000_000, 100, false, 0)]
    [InlineData(int.MaxValue, 2, false, 0)]
    public void PaginationPolicy_TryComputeOffset_GuardsOverflowAndNonPositiveInputs(
        int page, int pageSize, bool expectedOk, int expectedOffset)
    {
        var ok = PaginationPolicy.TryComputeOffset(page, pageSize, out var offset);
        ok.Should().Be(expectedOk);
        offset.Should().Be(expectedOffset);
    }

    [Theory]
    [InlineData(0, 20, 0)]
    [InlineData(1, 20, 1)]
    [InlineData(20, 20, 1)]
    [InlineData(21, 20, 2)]
    [InlineData(int.MaxValue, 100, 21_474_837)]
    public void PaginationPolicy_ComputeTotalPages_HandlesBoundariesWithoutOverflow(
        long totalCount, int pageSize, int expectedPages)
    {
        PaginationPolicy.ComputeTotalPages(totalCount, pageSize).Should().Be(expectedPages);
    }

    [Fact]
    public async Task StaffComplaints_OverflowPage_ReturnsEmptyPageWithoutException()
    {
        await using var db = TestDbContext.Create();
        var handler = new ListStaffComplaintsQueryHandler(
            db, new FakeCurrentUserService { UserId = 4, Role = nameof(UserRole.Staff) });

        var result = await handler.Handle(new ListStaffComplaintsQuery(Page: 50_000_000, PageSize: 100), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().BeEmpty();
        result.Value.TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task OperatorPaymentChannels_OverflowPage_AndTieBreaker_AreDeterministic()
    {
        await using var db = TestDbContext.Create();
        var c1 = OperatorPaymentChannel.Create(10, Now);
        var c2 = OperatorPaymentChannel.Create(11, Now);
        var c3 = OperatorPaymentChannel.Create(12, Now);
        db.OperatorPaymentChannels.AddRange(c1, c2, c3);
        await db.SaveChangesAsync();

        var handler = new ListOperatorPaymentChannelsQueryHandler(
            db, new FakeCurrentUserService { UserId = 1, Role = nameof(UserRole.Administrator) });

        var page1 = await handler.Handle(new ListOperatorPaymentChannelsQuery(StatusFilter: null, Page: 1, PageSize: 2), CancellationToken.None);
        var page2 = await handler.Handle(new ListOperatorPaymentChannelsQuery(StatusFilter: null, Page: 2, PageSize: 2), CancellationToken.None);
        var overflow = await handler.Handle(new ListOperatorPaymentChannelsQuery(StatusFilter: null, Page: 50_000_000, PageSize: 100), CancellationToken.None);

        page1.IsSuccess.Should().BeTrue();
        page2.IsSuccess.Should().BeTrue();
        overflow.IsSuccess.Should().BeTrue();

        page1.Value.TotalCount.Should().Be(3);
        page1.Value.Items.Select(x => x.ChannelId).Should().Equal(c3.Id, c2.Id);
        page2.Value.Items.Select(x => x.ChannelId).Should().Equal(c1.Id);
        overflow.Value.Items.Should().BeEmpty();
        overflow.Value.TotalCount.Should().Be(3);
    }

    [Fact]
    public async Task PayoutSettlements_PagesPersistedRowsInSqlAndHandlesOverflow()
    {
        await using var db = TestDbContext.Create();
        for (int i = 1; i <= 5; i++)
        {
            db.PayoutSettlements.Add(PayoutSettlement.Create(
                batchId: 1,
                bookingId: 100 + i,
                tourOperatorUserId: 7,
                runDate: new DateOnly(2026, 12, 10 + (i <= 2 ? 1 : 2)),
                kind: PayoutSettlementKind.Advance,
                grossAmount: 1_000_000m,
                commissionRate: 10m,
                commissionAmount: 100_000m,
                netAmount: 900_000m,
                debtOffsetAmount: 0m,
                payoutAmount: 900_000m,
                createdAtUtc: Now));
        }
        await db.SaveChangesAsync();

        var handler = new GetPayoutSettlementsQueryHandler(
            db,
            new FakeCurrentUserService { UserId = 1, Role = nameof(UserRole.Staff) },
            new DailyPayoutEligibilityReader(db),
            new FakeDateTimeProvider { UtcNow = Now });

        var p1 = await handler.Handle(new GetPayoutSettlementsQuery(PageNumber: 1, PageSize: 2), CancellationToken.None);
        var p2 = await handler.Handle(new GetPayoutSettlementsQuery(PageNumber: 2, PageSize: 2), CancellationToken.None);
        var p3 = await handler.Handle(new GetPayoutSettlementsQuery(PageNumber: 3, PageSize: 2), CancellationToken.None);
        var overflow = await handler.Handle(new GetPayoutSettlementsQuery(PageNumber: 50_000_000, PageSize: 100), CancellationToken.None);

        p1.IsSuccess.Should().BeTrue();
        p1.Value.TotalCount.Should().Be(5);
        p1.Value.Items.Should().HaveCount(2);
        p2.Value.Items.Should().HaveCount(2);
        p3.Value.Items.Should().HaveCount(1);

        var allIds = p1.Value.Items.Concat(p2.Value.Items).Concat(p3.Value.Items).Select(x => x.SettlementId).ToList();
        allIds.Should().OnlyHaveUniqueItems().And.HaveCount(5);

        overflow.IsSuccess.Should().BeTrue();
        overflow.Value.Items.Should().BeEmpty();
        overflow.Value.TotalCount.Should().Be(5);
    }

    [Fact]
    public async Task ProviderCommissionStatements_ReturnsGlobalSummaryAcrossAllPagesAndDeterministicOrder()
    {
        await using var db = TestDbContext.Create();
        var user = new User { Id = 201, FullName = "Provider", Email = "p@test.local", Role = UserRole.ServiceProvider, Status = AccountStatus.Active };
        var provider = ServiceProvider.Create("Prov Co", CommercialService.CategoryRestaurant, ServiceProvider.StatusActive);
        provider.AssignAccount(user);
        typeof(ServiceProvider).GetProperty(nameof(ServiceProvider.Id))!.SetValue(provider, 21L);
        db.Users.Add(user);
        db.ServiceProviders.Add(provider);

        var s1 = ServiceCommissionStatement.Create("STMT-1", 21L, "2026-11", 2, 200_000m, 20_000m, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 8));
        var s2 = ServiceCommissionStatement.Create("STMT-2", 21L, "2026-11", 3, 300_000m, 30_000m, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 8));
        var s3 = ServiceCommissionStatement.Create("STMT-3", 21L, "2026-10", 4, 400_000m, 40_000m, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 8));
        s3.ReportPayment("REF-3", Now);
        db.ServiceCommissionStatements.AddRange(s1, s2, s3);
        await db.SaveChangesAsync();

        var handler = new ProviderCommissionQueryHandler(db);
        var page1 = await handler.HandleAsync(new GetProviderStatementsQuery(user.Id, PageNumber: 1, PageSize: 1));
        var page2 = await handler.HandleAsync(new GetProviderStatementsQuery(user.Id, PageNumber: 2, PageSize: 1));

        page1.IsSuccess.Should().BeTrue();
        page1.Value.Items.Should().HaveCount(1);
        page1.Value.TotalCount.Should().Be(3);
        page1.Value.TotalPages.Should().Be(3);
        // Same Period & DueDate: tie-broken by Id DESC -> s2 before s1.
        page1.Value.Items[0].StatementCode.Should().Be("STMT-2");
        page2.Value.Items[0].StatementCode.Should().Be("STMT-1");

        var pagedWithSummary = page1.Value.Should().BeOfType<ProviderStatementPageDto>().Subject;
        pagedWithSummary.Summary.DueTotal.Should().Be(50_000m);
        pagedWithSummary.Summary.IssuedCount.Should().Be(2);
        pagedWithSummary.Summary.ReportedTotal.Should().Be(40_000m);
        pagedWithSummary.Summary.ReportedCount.Should().Be(1);
    }

    [Fact]
    public async Task OperatorTours_SupportsSearchEffectiveStatusAndStatusCounts()
    {
        await using var db = TestDbContext.Create();
        var opUser = new User { Id = 7, Email = "op@test.local", FullName = "Op", Role = UserRole.TourOperator, Status = AccountStatus.Active };
        db.Users.Add(opUser);
        db.OperatorProfiles.Add(new OperatorProfile
        {
            UserId = 7, User = opUser, CompanyName = "Tour Co", TaxCode = "TAX7",
            BusinessLicenseNo = "LIC7", ApprovalStatus = OperatorApprovalStatus.Approved
        });
        await TourAuthoringTestData.SeedReferenceDataAsync(db);
        var poi = (PointOfInterest)Activator.CreateInstance(typeof(PointOfInterest), nonPublic: true)!;
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Id))!.SetValue(poi, 88L);
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Status))!.SetValue(poi, PointOfInterestStatus.Active);
        db.PointsOfInterest.Add(poi);
        await db.SaveChangesAsync();

        var clock = new FakeDateTimeProvider { UtcNow = Now };
        var create = new CreateTourPackageCommandHandler(db, new FakeCurrentUserService { UserId = 7 }, clock);
        var cmd1 = new CreateTourPackageCommand(
            "Da Nang Coastal", "Desc", null, 1_000_000m, 1, [TourAuthoringTestData.DestinationId],
            TourAuthoringTestData.PolicyTemplateId, null, null,
            [new CreateTourItineraryItemRequest(1, 1, 88, new TimeOnly(8, 0), 60, null)],
            [new CreateTourScheduleRequest(Now.AddDays(3), Now.AddDays(3).AddHours(6), "Center", 20)],
            Guid.NewGuid());
        var cmd2 = cmd1 with { Title = "Hoi An Lanterns", IdempotencyKey = Guid.NewGuid() };
        var r1 = await create.Handle(cmd1, CancellationToken.None);
        var r2 = await create.Handle(cmd2, CancellationToken.None);
        r1.IsSuccess.Should().BeTrue();
        r2.IsSuccess.Should().BeTrue();

        var tour2 = await db.Tours.FindAsync(r2.Value.TourId);
        tour2!.SubmitForReview(Now);
        tour2.Approve(99, Now, publishedAtUtc: Now.AddMinutes(-1));
        await db.SaveChangesAsync();

        var handler = new ListOperatorToursQueryHandler(db, new FakeCurrentUserService { UserId = 7 }, clock);

        var published = await handler.Handle(
            new ListOperatorToursQuery(EffectiveStatus: "Published", Page: 1, PageSize: 10),
            CancellationToken.None);
        published.IsSuccess.Should().BeTrue();
        published.Value.Items.Should().ContainSingle(t => t.Id == r2.Value.TourId);
        published.Value.TotalPages.Should().Be(1);
        published.Value.StatusCounts.Should().NotBeNull();
        published.Value.StatusCounts!.All.Should().Be(2);
        published.Value.StatusCounts.Draft.Should().Be(1);
        published.Value.StatusCounts.Published.Should().Be(1);
        published.Value.StatusCounts.Approved.Should().Be(0);

        var searchByCode = await handler.Handle(
            new ListOperatorToursQuery(Search: $"TP-{r1.Value.TourId}"),
            CancellationToken.None);
        searchByCode.IsSuccess.Should().BeTrue();
        searchByCode.Value.Items.Should().ContainSingle(t => t.Id == r1.Value.TourId);
    }

    [Fact]
    public async Task OperatorCouponsPaged_FiltersStatusSearchAndReturnsTabCounts()
    {
        await using var db = TestDbContext.Create();
        var opUser = new User { Id = 7, Email = "op@test.local", FullName = "Op", Role = UserRole.TourOperator, Status = AccountStatus.Active };
        db.Users.Add(opUser);
        db.OperatorProfiles.Add(new OperatorProfile
        {
            UserId = 7, User = opUser, CompanyName = "Tour Co", TaxCode = "TAX7",
            BusinessLicenseNo = "LIC7", ApprovalStatus = OperatorApprovalStatus.Approved
        });
        await TourAuthoringTestData.SeedReferenceDataAsync(db);
        var poi = (PointOfInterest)Activator.CreateInstance(typeof(PointOfInterest), nonPublic: true)!;
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Id))!.SetValue(poi, 88L);
        typeof(PointOfInterest).GetProperty(nameof(PointOfInterest.Status))!.SetValue(poi, PointOfInterestStatus.Active);
        db.PointsOfInterest.Add(poi);
        await db.SaveChangesAsync();

        var clock = new FakeDateTimeProvider { UtcNow = Now };
        var create = new CreateTourPackageCommandHandler(db, new FakeCurrentUserService { UserId = 7 }, clock);
        var createdTour = await create.Handle(new CreateTourPackageCommand(
            "Sample", "Desc", null, 100_000m, 1, [TourAuthoringTestData.DestinationId],
            TourAuthoringTestData.PolicyTemplateId, null, null,
            [new CreateTourItineraryItemRequest(1, 1, 88, new TimeOnly(8, 0), 60, null)],
            [new CreateTourScheduleRequest(Now.AddDays(3), Now.AddDays(3).AddHours(6), "Center", 20)],
            Guid.NewGuid()), CancellationToken.None);
        createdTour.IsSuccess.Should().BeTrue();
        var tour = (await db.Tours.FindAsync(createdTour.Value.TourId))!;

        var active = Voucher.Create(7, "ACTIVE10", "Summer Deal", VoucherDiscountType.Flat, 10_000m, null, 50_000m, 10, 1, Now.AddDays(-1), Now.AddDays(5), [tour], Now.AddDays(-2));
        var scheduled = Voucher.Create(7, "FUTURE20", "Upcoming Deal", VoucherDiscountType.Flat, 20_000m, null, 50_000m, 10, 1, Now.AddDays(2), Now.AddDays(10), [tour], Now.AddDays(-1));
        var inactive = Voucher.Create(7, "OFF30", "Paused Deal", VoucherDiscountType.Flat, 30_000m, null, 50_000m, 10, 1, Now.AddDays(-1), Now.AddDays(10), [tour], Now);
        inactive.Deactivate(Now);
        db.Vouchers.AddRange(active, scheduled, inactive);
        await db.SaveChangesAsync();

        var handler = new ListOperatorCouponsPagedQueryHandler(
            db, new FakeCurrentUserService { UserId = 7 }, clock);

        var allPage = await handler.Handle(new ListOperatorCouponsPagedQuery(Page: 1, PageSize: 2), CancellationToken.None);
        allPage.IsSuccess.Should().BeTrue();
        allPage.Value.TotalCount.Should().Be(3);
        allPage.Value.TotalPages.Should().Be(2);
        allPage.Value.Items.Should().HaveCount(2);
        allPage.Value.TabCounts.All.Should().Be(3);
        allPage.Value.TabCounts.Active.Should().Be(1);
        allPage.Value.TabCounts.Scheduled.Should().Be(1);
        allPage.Value.TabCounts.Inactive.Should().Be(1);
        allPage.Value.TabCounts.Expired.Should().Be(0);
        allPage.Value.TotalRedemptions.Should().Be(0);

        var scheduledOnly = await handler.Handle(new ListOperatorCouponsPagedQuery(Status: "Scheduled"), CancellationToken.None);
        scheduledOnly.Value.Items.Should().ContainSingle(c => c.Code == "FUTURE20");

        var search = await handler.Handle(new ListOperatorCouponsPagedQuery(Search: "Summer"), CancellationToken.None);
        search.Value.Items.Should().ContainSingle(c => c.Code == "ACTIVE10");

        var overflow = await handler.Handle(new ListOperatorCouponsPagedQuery(Page: 50_000_000, PageSize: 100), CancellationToken.None);
        overflow.IsSuccess.Should().BeTrue();
        overflow.Value.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task ServiceOperations_OverflowPage_ReturnsEmptyArraySafely()
    {
        await using var db = TestDbContext.Create();
        db.Users.Add(new User { Id = 5, Email = "staff@test.local", FullName = "Staff", Role = UserRole.Staff, Status = AccountStatus.Active });
        await db.SaveChangesAsync();

        var handler = new ServiceOperationsHandler(
            db,
            new FakeCurrentUserService { UserId = 5, Role = nameof(UserRole.Staff) },
            new FakeDateTimeProvider { UtcNow = Now },
            new NoopProviderLock());

        var result = await handler.Handle(new ServiceOperations("staff", null, null, Page: 50_000_000), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task ModerationQueue_OutOfRangePage_ReturnsEmptyPageWithoutError()
    {
        await using var db = TestDbContext.Create();
        db.Users.Add(new User { Id = 9, Email = "staff@test.local", FullName = "Staff", Role = UserRole.Staff, Status = AccountStatus.Active });
        await db.SaveChangesAsync();

        var handler = new GetModerationQueueQueryHandler(
            db, new FakeCurrentUserService { UserId = 9, Role = nameof(UserRole.Staff) });

        var result = await handler.Handle(new GetModerationQueueQuery(Page: 50_000_000, PageSize: 100), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().BeEmpty();
        result.Value.TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task GroupMessages_WithSplitQuery_PagesByBeforeMessageId()
    {
        await using var db = TestDbContext.Create();
        var user = new User { Id = 1, Email = "t@test.local", FullName = "Alice", Role = UserRole.Traveler, Status = AccountStatus.Active };
        db.Users.Add(user);
        var group = TravelGroup.Create(10, 1, "Trip", Now);
        db.TravelGroups.Add(group);
        await db.SaveChangesAsync();
        db.GroupMembers.Add(GroupMember.CreateHost(group, 1, Now));
        db.GroupMessages.Add(new GroupMessage(group.Id, 1, GroupMessage.TextType, "First", null, Now.AddMinutes(-2), Guid.NewGuid()));
        db.GroupMessages.Add(new GroupMessage(group.Id, 1, GroupMessage.TextType, "Second", null, Now.AddMinutes(-1), Guid.NewGuid()));
        await db.SaveChangesAsync();

        var handler = new GetGroupMessagesQueryHandler(db);
        var page1 = await handler.Handle(new GetGroupMessagesQuery(group.Id, 1, Limit: 1), CancellationToken.None);

        page1.IsSuccess.Should().BeTrue();
        page1.Value.Should().ContainSingle(m => m.Content == "Second");

        var page2 = await handler.Handle(
            new GetGroupMessagesQuery(group.Id, 1, BeforeMessageId: page1.Value[0].MessageId, Limit: 10),
            CancellationToken.None);
        page2.IsSuccess.Should().BeTrue();
        page2.Value.Should().ContainSingle(m => m.Content == "First");
    }

    private sealed class NoopProviderLock : TripMate.Application.Features.ServiceProviderRequests.IServiceProviderRequestLock
    {
        public Task AcquireBookingAsync(long bookingId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task AcquireOperationAsync(long actorUserId, Guid key, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task AcquireAvailabilityAsync(long serviceId, DateTimeOffset startsAt, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

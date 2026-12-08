using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Admin.ContractTemplates.Common;
using TripMate.Application.Features.Tours.Shared;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Bookings.Contracts;

public sealed record GetContractPreviewPdfQuery(long ScheduleId, long VersionId) : IRequest<Result<byte[]>>;
public sealed record GetAcceptedBookingContractQuery(long BookingId) : IRequest<Result<AcceptedBookingContract>>;
public sealed record GetAcceptedBookingContractPdfQuery(long BookingId) : IRequest<Result<byte[]>>;
public sealed record AcceptedBookingContract(string VersionId, DateTimeOffset AcceptedAt, JsonElement Details);

public sealed class TravelerContractQueries(
    IApplicationDbContext db,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    IContractTemplateArtifactStorage storage)
    : IRequestHandler<GetContractPreviewPdfQuery, Result<byte[]>>,
      IRequestHandler<GetAcceptedBookingContractQuery, Result<AcceptedBookingContract>>,
      IRequestHandler<GetAcceptedBookingContractPdfQuery, Result<byte[]>>
{
    public async Task<Result<byte[]>> Handle(GetContractPreviewPdfQuery request, CancellationToken ct)
    {
        if (currentUser.UserId is not long travelerId || currentUser.Role != nameof(UserRole.Traveler)
            || !await db.Users.AnyAsync(user => user.Id == travelerId && user.Role == UserRole.Traveler
                && user.Status == AccountStatus.Active, ct))
            return Missing<byte[]>();

        var schedule = await db.TourSchedules.AsNoTracking().Include(item => item.Tour).SingleOrDefaultAsync(item => item.Id == request.ScheduleId, ct);
        var now = clock.UtcNow;
        if (schedule is null || !schedule.IsOpenForBooking(now)
            || !await TourVisibility.IsPublicAsync(db.Tours, schedule.TourId, now, ct)
            || await BookingContractTerms.ReadVersionAsync(db, schedule.Tour.OperatorUserId, ct) != request.VersionId)
            return Missing<byte[]>();

        var key = await db.TourContractVersions.Where(item => item.Id == request.VersionId && item.OperatorUserId == schedule.Tour.OperatorUserId)
            .Select(item => item.StorageKey).SingleOrDefaultAsync(ct);
        return key is null ? Missing<byte[]>() : await storage.ReadAsync(key, ct);
    }

    public async Task<Result<AcceptedBookingContract>> Handle(GetAcceptedBookingContractQuery request, CancellationToken ct)
    {
        var accepted = await OwnedAcceptance(request.BookingId).SingleOrDefaultAsync(ct);
        if (accepted is null)
            return Missing<AcceptedBookingContract>();

        using var details = JsonDocument.Parse(accepted.AcceptedBookingDetails);
        return Result.Success(new AcceptedBookingContract(
            accepted.ContractVersionId.ToString(), accepted.AcceptedAt, details.RootElement.Clone()));
    }

    public async Task<Result<byte[]>> Handle(GetAcceptedBookingContractPdfQuery request, CancellationToken ct)
    {
        var key = await (from accepted in OwnedAcceptance(request.BookingId)
                         join version in db.TourContractVersions on accepted.ContractVersionId equals version.Id
                         select version.StorageKey).SingleOrDefaultAsync(ct);
        return key is null ? Missing<byte[]>() : await storage.ReadAsync(key, ct);
    }

    private IQueryable<TripMate.Domain.Entities.BookingContractAcceptance> OwnedAcceptance(long bookingId) =>
        db.BookingContractAcceptances.AsNoTracking().Where(item => item.BookingId == bookingId
            && item.AcceptedBy == currentUser.UserId && item.Booking.TravelerUserId == currentUser.UserId
            && db.Users.Any(user => user.Id == item.AcceptedBy && user.Role == UserRole.Traveler
                && user.Status == AccountStatus.Active));

    private static Result<T> Missing<T>() =>
        Result.Failure<T>(ContractTemplateDocumentErrors.DocumentNotFound, "Tour contract not found.");
}
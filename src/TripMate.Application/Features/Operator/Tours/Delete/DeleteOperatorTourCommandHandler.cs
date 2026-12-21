using System.Text.Json;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.Tours.Delete;

public sealed class DeleteOperatorTourCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    IDateTimeProvider clock)
    : IRequestHandler<DeleteOperatorTourCommand, Result>
{
    public async Task<Result> Handle(DeleteOperatorTourCommand request, CancellationToken cancellationToken)
    {
        if (!currentUser.UserId.HasValue)
            return Result.Failure(OperatorTourErrorCodes.AccessRequired, "An active approved Tour Operator account is required.");

        long operatorId = currentUser.UserId.Value;
        return await dbContext.ExecuteInSerializableTransactionAsync(async transactionCancellationToken =>
        {
            bool eligible = await dbContext.OperatorProfiles.AsNoTracking().AnyAsync(profile =>
                profile.UserId == operatorId &&
                profile.ApprovalStatus == OperatorApprovalStatus.Approved &&
                profile.User.Role == UserRole.TourOperator &&
                profile.User.Status == AccountStatus.Active,
                transactionCancellationToken);
            if (!eligible)
                return Result.Failure(OperatorTourErrorCodes.AccessRequired, "An active approved Tour Operator account is required.");

            var tour = await dbContext.Tours.SingleOrDefaultAsync(
                t => t.Id == request.TourId && t.OperatorUserId == operatorId,
                transactionCancellationToken);
            if (tour is null) return Result.Failure(OperatorTourErrorCodes.TourNotFound, "The tour is unavailable.");
            if (tour.Status is not (TourStatus.Draft or TourStatus.Rejected))
                return Result.Failure(OperatorTourErrorCodes.InvalidState, "Only draft or rejected tours can be deleted.");

            bool hasChildRevisions = await dbContext.Tours.AsNoTracking().AnyAsync(
                candidate => candidate.VersionRootTourId == tour.Id && candidate.Id != tour.Id,
                transactionCancellationToken);
            if (hasChildRevisions)
            {
                return Result.Failure(
                    OperatorTourErrorCodes.InvalidState,
                    "A tour with descendant revisions cannot be deleted.");
            }

            var schedules = await dbContext.TourSchedules
                .Where(schedule => schedule.TourId == tour.Id)
                .ToListAsync(transactionCancellationToken);
            var scheduleIds = schedules.Select(schedule => schedule.Id).ToArray();

            bool hasHistoricalReferences =
                (scheduleIds.Length > 0 && (
                    await dbContext.Bookings.AsNoTracking().AnyAsync(
                        booking => scheduleIds.Contains(booking.TourScheduleId),
                        transactionCancellationToken)
                    || await dbContext.EmergencyTourCancellationOperations.AsNoTracking().AnyAsync(
                        op => scheduleIds.Contains(op.TourScheduleId),
                        transactionCancellationToken)))
                || await dbContext.Itineraries.AsNoTracking().AnyAsync(
                    itinerary => itinerary.SourceTourId == tour.Id,
                    transactionCancellationToken)
                || await dbContext.TripReviews.AsNoTracking().AnyAsync(
                    review => review.TourId == tour.Id,
                    transactionCancellationToken)
                || await dbContext.RevenueExports.AsNoTracking().AnyAsync(
                    export => export.TourId == tour.Id,
                    transactionCancellationToken);
            if (hasHistoricalReferences)
            {
                return Result.Failure(
                    OperatorTourErrorCodes.InvalidState,
                    "A tour referenced by bookings, itineraries, reviews, or operational records cannot be deleted.");
            }

            DateTimeOffset now = clock.UtcNow;

            var createOps = await dbContext.TourPackageCreateOperations
                .Where(op => op.TourId == tour.Id)
                .ToListAsync(transactionCancellationToken);
            if (createOps.Count > 0)
            {
                dbContext.TourPackageCreateOperations.RemoveRange(createOps);
            }

            var departureCreateOps = await dbContext.TourDepartureCreateOperations
                .Where(op => op.TourId == tour.Id
                    || (scheduleIds.Length > 0 && op.ScheduleId.HasValue && scheduleIds.Contains(op.ScheduleId.Value)))
                .ToListAsync(transactionCancellationToken);
            if (departureCreateOps.Count > 0)
            {
                dbContext.TourDepartureCreateOperations.RemoveRange(departureCreateOps);
            }

            if (scheduleIds.Length > 0)
            {
                var weatherReviews = await dbContext.WeatherSafetyReviews
                    .Where(review => scheduleIds.Contains(review.TourScheduleId))
                    .ToListAsync(transactionCancellationToken);
                if (weatherReviews.Count > 0)
                {
                    dbContext.WeatherSafetyReviews.RemoveRange(weatherReviews);
                }
            }

            var recommendationLogs = await dbContext.TourRecommendationLogs
                .Where(log => log.TourId == tour.Id)
                .ToListAsync(transactionCancellationToken);
            if (recommendationLogs.Count > 0)
            {
                dbContext.TourRecommendationLogs.RemoveRange(recommendationLogs);
            }

            var activeMediaPublicIds = await dbContext.TourMedia
                .Where(media => media.TourId == tour.Id && media.LifecycleStatus == TourMediaLifecycleStatus.Active)
                .Select(media => media.CloudinaryPublicId)
                .ToListAsync(transactionCancellationToken);
            if (activeMediaPublicIds.Count > 0)
            {
                var queuedPublicIds = await dbContext.TourMediaCleanupOutbox
                    .Where(item => activeMediaPublicIds.Contains(item.CloudinaryPublicId))
                    .Select(item => item.CloudinaryPublicId)
                    .ToListAsync(transactionCancellationToken);
                var queuedSet = queuedPublicIds.ToHashSet(StringComparer.Ordinal);
                foreach (string publicId in activeMediaPublicIds.Where(id => !queuedSet.Contains(id)))
                {
                    dbContext.TourMediaCleanupOutbox.Add(
                        TourMediaCleanupOutboxItem.CreateForOrphanedProviderAsset(publicId, now));
                }
            }

            if (tour.VersionRootTourId == tour.Id)
            {
                tour.ClearVersionRootForDelete();
            }

            // Flush dependent NO ACTION records (and version root clearance) before removing
            // schedules and the tour itself so SQL Server executes deletes in valid FK order.
            await dbContext.SaveChangesAsync(transactionCancellationToken);

            // Schedules deliberately use a database NO ACTION relation because a sold schedule must
            // never disappear. Draft/rejected schedules have no bookings and are removed explicitly.
            if (schedules.Count > 0)
            {
                dbContext.TourSchedules.RemoveRange(schedules);
            }
            dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(
                operatorId, AuditActionTypes.TourDeleted, AuditEntityTypes.Tour, tour.Id, now,
                AuditOutcome.Success,
                beforeData: JsonSerializer.Serialize(new { tour.Title, Status = tour.Status.ToString(), tour.VersionNo })));
            dbContext.Tours.Remove(tour);
            dbContext.EnqueueTourSearchIndexSync(tour.Id, now);
            await dbContext.SaveChangesAsync(transactionCancellationToken);
            return Result.Success();
        }, cancellationToken);
    }
}
using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Application.Features.Operator.Tours.PendingChanges.Common;
using TripMate.Domain.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Operator.Tours.PendingChanges.Approve;

/// <summary>
/// Approves a PendingReview draft version (spec TM-82 §5.7). The decision, the live Tour mutation,
/// and the audit log all commit together in one serializable transaction; the in-app notification
/// is attempted only after that commit (spec §3 point B/G5), via <see cref="TourPendingChangeNotices"/>.
/// </summary>
public sealed class ApprovePendingChangeCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    IDateTimeProvider clock,
    ILogger<ApprovePendingChangeCommandHandler> logger)
    : IRequestHandler<ApprovePendingChangeCommand, Result<PendingChangeDecisionResponse>>
{
    public async Task<Result<PendingChangeDecisionResponse>> Handle(
        ApprovePendingChangeCommand request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is null || currentUser.Role != nameof(UserRole.Staff))
        {
            return Result.Failure<PendingChangeDecisionResponse>(
                OperatorTourErrorCodes.AdminAccessRequired, "Staff access is required.");
        }
        if (!await StaffReviewAccess.IsActiveStaffAsync(dbContext, currentUser, cancellationToken))
        {
            return Result.Failure<PendingChangeDecisionResponse>(
                OperatorTourErrorCodes.AdminAccessRequired, "Staff access is required.");
        }
        long adminUserId = currentUser.UserId.Value;

        long submittedByUserId = 0;
        string tourTitle = string.Empty;
        // The Result variant rolls the transaction back on a returned failure, so a failure found
        // after Phase 1 below never leaves the old children deleted.
        Result<PendingChangeDecisionResponse> decision = await dbContext.ExecuteInSerializableResultTransactionAsync(
            async transactionCancellationToken =>
        {
            TourPendingChangeSet? changeSet = await dbContext.TourPendingChangeSets
                .SingleOrDefaultAsync(candidate => candidate.Id == request.PendingChangeId,
                    transactionCancellationToken);
            if (changeSet is null)
            {
                return Result.Failure<PendingChangeDecisionResponse>(
                    OperatorTourErrorCodes.PendingChangeNotFound, "The draft version is unavailable.");
            }
            if (changeSet.Status != TourPendingChangeStatus.PendingReview)
            {
                return Result.Failure<PendingChangeDecisionResponse>(OperatorTourErrorCodes.InvalidState,
                    "MSG133: the draft version is no longer pending approval.");
            }

            Tour? tour = await dbContext.Tours
                .Include(candidate => candidate.Destinations)
                .Include(candidate => candidate.ItineraryItems)
                .Include(candidate => candidate.Schedules)
                .Include(candidate => candidate.CancellationPolicyRules)
                .SingleOrDefaultAsync(candidate => candidate.Id == changeSet.TourId, transactionCancellationToken);
            if (tour is null || tour.Status is not (TourStatus.Approved or TourStatus.Published))
            {
                return Result.Failure<PendingChangeDecisionResponse>(OperatorTourErrorCodes.InvalidState,
                    "The live tour is no longer Approved or Published.");
            }

            var liveSchedulesById = tour.Schedules.ToDictionary(schedule => schedule.Id);
            var proposedSchedules = PendingChangePayload.DeserializeSchedules(changeSet.SchedulesJson);
            foreach (var proposed in proposedSchedules)
            {
                if (proposed.ScheduleId is { } scheduleId
                    && liveSchedulesById.TryGetValue(scheduleId, out var liveSchedule)
                    && proposed.TotalCapacity < liveSchedule.ReservedCapacity)
                {
                    return Result.Failure<PendingChangeDecisionResponse>(
                        OperatorTourErrorCodes.ScheduleHasActiveBookings,
                        "MSG143: the capacity cannot be reduced below the number of slots already sold.");
                }

                if (proposed.ScheduleId is { } lockedScheduleId
                    && liveSchedulesById.TryGetValue(lockedScheduleId, out var lockedSchedule))
                {
                    var soldScheduleCheck = SoldScheduleChangeGuard.Validate(lockedSchedule, proposed);
                    if (soldScheduleCheck.IsFailure)
                    {
                        return Result.Failure<PendingChangeDecisionResponse>(
                            soldScheduleCheck.ErrorCode!, soldScheduleCheck.ErrorMessage!);
                    }
                }
            }

            // Travelers holding seats are told when the meeting point of their departure moves.
            var meetingPointChanges = proposedSchedules
                .Where(proposed => proposed.ScheduleId is { } id
                    && liveSchedulesById.TryGetValue(id, out var live)
                    && live.ReservedCapacity > 0
                    && SoldScheduleChangeGuard.MeetingPointChanged(live, proposed))
                .ToDictionary(proposed => proposed.ScheduleId!.Value, proposed => proposed.MeetingPoint?.Trim());

            CancellationPolicyTemplate? policy = await dbContext.CancellationPolicyTemplates
                .Include(template => template.Rules)
                .SingleOrDefaultAsync(template => template.Id == changeSet.CancellationPolicyTemplateId,
                    transactionCancellationToken);
            if (policy is null)
            {
                return Result.Failure<PendingChangeDecisionResponse>(
                    OperatorTourErrorCodes.CancellationPolicyUnavailable, "The selected cancellation policy is unavailable.");
            }

            // Cheap pre-check mirroring Tour.ApplyPendingChange, so an unusable stored draft is
            // rejected before Phase 1 deletes anything.
            if (proposedSchedules.Count == 0 || PendingChangePayload
                    .DeserializeItineraryItems(changeSet.ItineraryItemsJson).Count == 0)
            {
                return Result.Failure<PendingChangeDecisionResponse>(
                    OperatorTourErrorCodes.PendingChangeReviewPrerequisitesMissing,
                    "The draft version is missing required itinerary days or departures.");
            }

            DateTimeOffset now = clock.UtcNow;
            var proposedScheduleEntities = proposedSchedules.Select(proposed =>
            {
                var schedule = TourSchedule.Create(proposed.StartAtUtc, proposed.EndAtUtc,
                    proposed.MeetingPoint, proposed.TotalCapacity, now, proposed.MinimumCapacity,
                    proposed.RegistrationDeadlineAtUtc, proposed.AdultPrice, proposed.ChildPrice,
                    proposed.InfantPrice, proposed.MeetingLatitude, proposed.MeetingLongitude);
                schedule.Id = proposed.ScheduleId ?? 0;
                return schedule;
            }).ToList();
            var proposedItineraryItems = PendingChangePayload
                .DeserializeItineraryItems(changeSet.ItineraryItemsJson)
                .Select(item => TourItineraryItem.Create(item.DayNo, item.SequenceNo, item.PoiId,
                    item.PlannedTime, item.StayDurationMinutes, item.Notes, item.IsRequiredForWeather,
                    item.TransportModeToNext))
                .ToList();
            var destinationIds = PendingChangePayload.DeserializeDestinationIds(changeSet.DestinationIdsJson);

            // Phase 1: delete the old destinations/itinerary items/cancellation policy rules and
            // save first. Each of these children carries a unique key ((tour_id, destination_id);
            // (tour_id, day_no, sequence_no); (tour_id, days_before_departure)) that a re-approved
            // draft version commonly reproduces unchanged — deleting and re-inserting equal keys
            // in one SaveChanges is not safe (mirrors UpdateTourDraftCommandHandler's own 2-phase
            // save). Schedules are excluded: ApplyPendingChange reconciles them in place by id,
            // never destroying a row that still exists.
            dbContext.TourDestinations.RemoveRange(tour.Destinations.ToList());
            dbContext.TourItineraryItems.RemoveRange(tour.ItineraryItems.ToList());
            dbContext.TourCancellationPolicyRules.RemoveRange(tour.CancellationPolicyRules.ToList());
            await dbContext.SaveChangesAsync(transactionCancellationToken);

            // Schedules the draft omits are pruned only when nothing references them (TM-82
            // amendment 1, D1/D2): bookings, emergency cancellations, weather reviews and
            // add-departure receipts all hold NO ACTION foreign keys to the schedule row.
            var proposedIds = proposedSchedules.Where(item => item.ScheduleId.HasValue)
                .Select(item => item.ScheduleId!.Value).ToHashSet();
            long[] omittedIds = tour.Schedules.Where(schedule => !proposedIds.Contains(schedule.Id))
                .Select(schedule => schedule.Id).ToArray();
            IReadOnlyCollection<long> referencedIds = await LoadReferencedScheduleIdsAsync(
                omittedIds, transactionCancellationToken);
            var scheduleSnapshot = tour.Schedules.ToList();

            // Phase 2: write the replacement children together with the scalar/schedule changes.
            try
            {
                tour.ApplyPendingChange(
                    changeSet.CategoryId == 0 ? null : changeSet.CategoryId, changeSet.Title, changeSet.Description,
                    changeSet.BasePrice, changeSet.DurationDays, changeSet.Inclusions, changeSet.Exclusions,
                    changeSet.Highlights, changeSet.TravellerRequirements, changeSet.TimeZoneId, destinationIds,
                    changeSet.DestinationSummary, policy, proposedItineraryItems, proposedScheduleEntities, now,
                    changeSet.TransportMode, referencedIds);
            }
            catch (ArgumentException exception)
            {
                logger.LogWarning(exception,
                    "Draft version {PendingChangeId} of tour {TourId} failed domain validation on approval.",
                    changeSet.Id, tour.Id);
                return Result.Failure<PendingChangeDecisionResponse>(
                    OperatorTourErrorCodes.PendingChangeReviewPrerequisitesMissing,
                    "The draft version no longer satisfies the required fields.");
            }

            // Tour -> TourSchedules is NO ACTION with a required tour_id: a schedule dropped from the
            // collection must be deleted explicitly or EF reports a severed association (HTTP 500).
            var prunedSchedules = scheduleSnapshot.Where(schedule => !tour.Schedules.Contains(schedule)).ToList();
            dbContext.TourSchedules.RemoveRange(prunedSchedules);
            if (prunedSchedules.Count > 0 || referencedIds.Count > 0)
            {
                logger.LogInformation(
                    "Approving draft version {PendingChangeId} of tour {TourId}: pruned schedules [{Pruned}], kept referenced omitted schedules [{Kept}].",
                    changeSet.Id, tour.Id, string.Join(",", prunedSchedules.Select(schedule => schedule.Id)),
                    string.Join(",", referencedIds));
            }

            if (meetingPointChanges.Count > 0)
                await NotifyMeetingPointChangesAsync(tour, meetingPointChanges, now, transactionCancellationToken);

            changeSet.MarkApplied(adminUserId, now);
            dbContext.AuditLogs.Add(AuditLog.CreateRecordedOutcome(adminUserId,
                AuditActionTypes.TourPendingChangeApproved, AuditEntityTypes.Tour, tour.Id, now,
                AuditOutcome.Success));
            dbContext.EnqueueTourSearchIndexSync(tour.Id, now);
            try
            {
                await dbContext.SaveChangesAsync(transactionCancellationToken);
            }
            catch (DbUpdateException exception)
            {
                logger.LogError(exception,
                    "Approving draft version {PendingChangeId} of tour {TourId} failed to persist.",
                    changeSet.Id, tour.Id);
                return Result.Failure<PendingChangeDecisionResponse>(
                    OperatorTourErrorCodes.ServiceUnavailable, "MSG127: the system is temporarily unavailable.");
            }

            submittedByUserId = changeSet.SubmittedByUserId;
            tourTitle = tour.Title;
            return Result.Success(new PendingChangeDecisionResponse(
                changeSet.Id, tour.Id, changeSet.Status.ToString(), tour.Status.ToString(),
                "MSG144: the approval is confirmed and stored."));
        }, cancellationToken);

        if (decision.IsSuccess)
        {
            await TourPendingChangeNotices.NotifyOperatorAsync(
                dbContext, logger, submittedByUserId,
                Notification.TourPendingChangeApprovedType, Notification.TourPendingChangeApprovedTitle,
                $"Your draft version for \"{tourTitle}\" was approved.",
                decision.Value.Id, adminUserId, clock.UtcNow, cancellationToken);
        }

        return decision;
    }

    private async Task NotifyMeetingPointChangesAsync(Tour tour, IReadOnlyDictionary<long, string?> changes,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        long[] scheduleIds = changes.Keys.ToArray();
        var bookings = await dbContext.Bookings.AsNoTracking()
            .Where(booking => scheduleIds.Contains(booking.TourScheduleId)
                && (booking.Status == BookingStatus.PendingPayment
                    || booking.Status == BookingStatus.DepositPaid
                    || booking.Status == BookingStatus.Confirmed))
            .Select(booking => new { booking.Id, booking.TravelerUserId, booking.BookingCode, booking.TourScheduleId })
            .ToListAsync(cancellationToken);
        foreach (var booking in bookings)
        {
            string meetingPoint = string.IsNullOrWhiteSpace(changes[booking.TourScheduleId])
                ? "(nhà điều hành sẽ thông báo sau)"
                : changes[booking.TourScheduleId]!;
            string body = $"Điểm hẹn của tour {tour.Title} (đơn {booking.BookingCode}) đã đổi thành: {meetingPoint}. "
                + "Ngày giờ khởi hành không thay đổi. Nếu điểm hẹn mới không phù hợp, bạn có thể liên hệ nhà điều hành hoặc hủy đơn theo chính sách.";
            if (body.Length > 1000) body = body[..997] + "...";
            dbContext.Notifications.Add(new Notification
            {
                UserId = booking.TravelerUserId,
                Channel = NotificationChannel.InApp,
                Type = Notification.TourMeetingPointChangedType,
                Title = "Điểm hẹn tour đã thay đổi",
                Body = body,
                RelatedEntityType = Notification.BookingRelatedEntityType,
                RelatedEntityId = booking.Id,
                Status = NotificationStatus.Pending,
                CreatedAtUtc = now,
            });
        }
    }

    private async Task<IReadOnlyCollection<long>> LoadReferencedScheduleIdsAsync(
        long[] candidateIds, CancellationToken cancellationToken)
    {
        if (candidateIds.Length == 0)
        {
            return [];
        }

        var referenced = new HashSet<long>();
        referenced.UnionWith(await dbContext.Bookings
            .Where(booking => candidateIds.Contains(booking.TourScheduleId))
            .Select(booking => booking.TourScheduleId).Distinct().ToListAsync(cancellationToken));
        referenced.UnionWith(await dbContext.EmergencyTourCancellationOperations
            .Where(operation => candidateIds.Contains(operation.TourScheduleId))
            .Select(operation => operation.TourScheduleId).Distinct().ToListAsync(cancellationToken));
        referenced.UnionWith(await dbContext.WeatherSafetyReviews
            .Where(review => candidateIds.Contains(review.TourScheduleId))
            .Select(review => review.TourScheduleId).Distinct().ToListAsync(cancellationToken));
        referenced.UnionWith(await dbContext.TourDepartureCreateOperations
            .Where(operation => operation.ScheduleId != null && candidateIds.Contains(operation.ScheduleId.Value))
            .Select(operation => operation.ScheduleId!.Value).Distinct().ToListAsync(cancellationToken));
        return referenced;
    }
}
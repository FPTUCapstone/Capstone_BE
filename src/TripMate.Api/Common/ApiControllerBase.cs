using MediatR;

using Microsoft.AspNetCore.Mvc;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Admin.LandingContent.Common;
using TripMate.Application.Features.Admin.Users.Common;
using TripMate.Application.Features.Authentication.Common;
using TripMate.Application.Features.Bookings.Common;
using TripMate.Application.Features.Bookings.Refunds;
using TripMate.Application.Features.CommercialServices.Common;
using TripMate.Application.Features.Complaints.PartialRefundProposals;
using TripMate.Application.Features.Coupons.Common;
using TripMate.Application.Features.Navigation.Common;
using TripMate.Application.Features.OfflineSync.Common;
using TripMate.Application.Features.Operator.CheckIn.Common;
using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Application.Features.Operator.Tours.Emergency;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.Public.LandingContent;
using TripMate.Application.Features.RecommendationFeedback.Common;
using TripMate.Application.Features.Rerouting.Common;
using TripMate.Application.Features.Scheduling.Common;
using TripMate.Application.Features.Tickets.Common;
using TripMate.Application.Features.TourMedia.Common;
using TripMate.Application.Features.TourRecommendations.Common;
using TripMate.Application.Features.Tours.Shared;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Application.Features.Traveler.PostTripComplaints.Common;
using TripMate.Application.Features.TripAlerts.Common;
using TripMate.Application.Features.TripHistory.Common;
using TripMate.Application.Features.TripReviews.Common;

namespace TripMate.Api.Common;

[ApiController]
public abstract class ApiControllerBase(ISender sender) : ControllerBase
{
    protected ISender Sender { get; } = sender;

    protected ActionResult Success<T>(
        T data,
        int statusCode = StatusCodes.Status200OK,
        string message = "Success")
    {
        var response = ApiResponse<T>.SuccessResponse(
            data,
            statusCode,
            message);

        return StatusCode(statusCode, response);
    }

    protected ActionResult Error(
        int statusCode,
        string message,
        object? errors = null)
    {
        var response = ApiResponse<object>.ErrorResponse(
            statusCode,
            message,
            errors);

        return StatusCode(statusCode, response);
    }

    protected ActionResult HandleFailure(Result result)
    {
        var statusCode = result.ErrorCode switch
        {
            "staff_complaint.forbidden" => StatusCodes.Status403Forbidden,
            "staff_complaint.not_found" => StatusCodes.Status404NotFound,
            "staff_complaint.conflict" => StatusCodes.Status409Conflict,
            "staff_complaint.invalid" => StatusCodes.Status400BadRequest,
            "staff_complaint.unavailable" => StatusCodes.Status503ServiceUnavailable,
            "contract.forbidden" => StatusCodes.Status403Forbidden,
            "contract.not_found" => StatusCodes.Status404NotFound,
            "contract.conflict" => StatusCodes.Status409Conflict,
            "contract.otp_cooldown" => StatusCodes.Status429TooManyRequests,
            "contract.signature_too_large" => StatusCodes.Status413PayloadTooLarge,
            "contract.unavailable" or "contract.document_unavailable" or "contract.template_unavailable" or
                "contract.otp_delivery_unavailable" => StatusCodes.Status503ServiceUnavailable,
            TripMate.Application.Features.Admin.ContractTemplates.ContractTemplateErrors.Forbidden => StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Admin.ContractTemplates.ContractTemplateErrors.NotFound or
                TripMate.Application.Features.Admin.ContractTemplates.Common.ContractTemplateDocumentErrors.DocumentNotFound => StatusCodes.Status404NotFound,
            TripMate.Application.Features.Admin.ContractTemplates.ContractTemplateErrors.Conflict => StatusCodes.Status409Conflict,
            TripMate.Application.Features.Admin.ContractTemplates.Common.ContractTemplateDocumentErrors.DocumentTooLarge => StatusCodes.Status413PayloadTooLarge,
            TripMate.Application.Features.Admin.ContractTemplates.Common.ContractTemplateDocumentErrors.RendererUnavailable or
                TripMate.Application.Features.Admin.ContractTemplates.Common.ContractTemplateDocumentErrors.StorageUnavailable => StatusCodes.Status503ServiceUnavailable,
            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.LocationSharingNotEnabled or
            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.LocationSharingSessionExpired => StatusCodes.Status409Conflict,
            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.MessageCreatorRequired => StatusCodes.Status403Forbidden,
            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.MessageEditConflict => StatusCodes.Status409Conflict,
            TripMate.Application.Features.Admin.UserAccounts.UserAccountErrors.Forbidden => StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Admin.UserAccounts.UserAccountErrors.NotFound => StatusCodes.Status404NotFound,
            TripMate.Application.Features.Admin.UserAccounts.UserAccountErrors.InvalidRequest or
            TripMate.Application.Features.Admin.UserAccounts.UserAccountErrors.InvalidDateRange => StatusCodes.Status400BadRequest,
            TripMate.Application.Features.Admin.UserAccounts.UserAccountErrors.Conflict or
            TripMate.Application.Features.Admin.UserAccounts.UserAccountErrors.OutstandingDebt or
            TripMate.Application.Features.Admin.UserAccounts.UserAccountErrors.ProviderSettlementUnavailable => StatusCodes.Status409Conflict,
            TripMate.Application.Features.SupportChat.SupportChatErrors.Unauthorized => StatusCodes.Status401Unauthorized,
            TripMate.Application.Features.SupportChat.SupportChatErrors.Forbidden => StatusCodes.Status403Forbidden,
            TripMate.Application.Features.SupportChat.SupportChatErrors.Unavailable => StatusCodes.Status503ServiceUnavailable,
            TripMate.Application.Features.Weather.PublicForecast.PublicWeatherForecastErrors.Unavailable =>
                StatusCodes.Status503ServiceUnavailable,
            TripMate.Application.Features.SupportChat.SupportChatErrors.InvalidRequest => StatusCodes.Status400BadRequest,
            TripMate.Application.Features.PointsOfInterest.Deactivate.PoiDeactivationErrors.Forbidden =>
                StatusCodes.Status403Forbidden,
            TripMate.Application.Features.PointsOfInterest.Deactivate.PoiDeactivationErrors.NotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.PointsOfInterest.Deactivate.PoiDeactivationErrors.AlreadyInactive or
            TripMate.Application.Features.PointsOfInterest.Deactivate.PoiDeactivationErrors.ReferenceMismatch =>
                StatusCodes.Status409Conflict,
            TripMate.Application.Features.PointsOfInterest.Deactivate.PoiDeactivationErrors.Unavailable =>
                StatusCodes.Status503ServiceUnavailable,
            TripMate.Application.Features.PointsOfInterest.Deactivate.PoiDeactivationErrors.Msg123 or
            TripMate.Application.Features.PointsOfInterest.Deactivate.PoiDeactivationErrors.InvalidInput =>
                StatusCodes.Status400BadRequest,
            TripMate.Application.Features.Routes.RouteErrors.NotFound => StatusCodes.Status404NotFound,
            TripMate.Application.Features.Routes.RouteErrors.DuplicateSubmission
                or TripMate.Application.Features.Routes.RouteErrors.DuplicateRoute
                or TripMate.Application.Features.Routes.RouteErrors.StaleVersion
                or TripMate.Application.Features.Routes.RouteErrors.AlreadyActive
                or TripMate.Application.Features.Routes.RouteErrors.AlreadyInactive => StatusCodes.Status409Conflict,
            AuthErrorCodes.InvalidCredentials =>
                StatusCodes.Status401Unauthorized,

            AuthErrorCodes.AuthTokenInvalid =>
                StatusCodes.Status401Unauthorized,

            AuthErrorCodes.Msg14 =>
                StatusCodes.Status401Unauthorized,

            AuthErrorCodes.AccountPendingVerification =>
                StatusCodes.Status403Forbidden,

            AuthErrorCodes.AccountStateUnresolved =>
                StatusCodes.Status403Forbidden,

            AuthErrorCodes.AccountPendingApproval =>
                StatusCodes.Status403Forbidden,

            AuthErrorCodes.MsgEmailNotVerified =>
                StatusCodes.Status403Forbidden,

            AuthErrorCodes.AccountLocked =>
                StatusCodes.Status403Forbidden,

            AuthErrorCodes.LoginTemporarilyLocked =>
                StatusCodes.Status423Locked,

            AuthErrorCodes.AccountInactive =>
                StatusCodes.Status403Forbidden,

            AuthErrorCodes.AdminAccessRequired =>
                StatusCodes.Status403Forbidden,

            AuthErrorCodes.AdminGoogleSignInDisabled =>
                StatusCodes.Status403Forbidden,

            AuthErrorCodes.AdminMobileSignInDisabled =>
                StatusCodes.Status403Forbidden,

            AuthErrorCodes.LocalPasswordUnavailable =>
                StatusCodes.Status403Forbidden,

            AuthErrorCodes.VerificationUnavailable =>
                StatusCodes.Status503ServiceUnavailable,

            AuthErrorCodes.FirebaseUnavailable =>
                StatusCodes.Status503ServiceUnavailable,

            AuthErrorCodes.MsgEmailSendFailed =>
                StatusCodes.Status503ServiceUnavailable,

            AuthErrorCodes.MsgCooldown =>
                StatusCodes.Status429TooManyRequests,

            AuthErrorCodes.VerificationResendNotAllowed =>
                StatusCodes.Status409Conflict,

            AuthErrorCodes.EmailAlreadyRegistered =>
                StatusCodes.Status409Conflict,

            AuthErrorCodes.MsgPhoneDup =>
                StatusCodes.Status409Conflict,

            AuthErrorCodes.Msg159 or AuthErrorCodes.Msg160 =>
                StatusCodes.Status409Conflict,

            AuthErrorCodes.Msg127 =>
                StatusCodes.Status503ServiceUnavailable,

            TripMate.Application.Features.Operator.Application.Common.OperatorApplicationErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,

            TripMate.Application.Features.Operator.Application.Common.OperatorApplicationErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,

            TripMate.Application.Features.Operator.Application.Common.OperatorApplicationErrorCodes.NotRejected =>
                StatusCodes.Status409Conflict,

            TripMate.Application.Features.Operator.Application.Common.OperatorApplicationErrorCodes.MissingBusinessLicense or
                TripMate.Application.Features.Operator.Application.Common.OperatorApplicationErrorCodes.InvalidDocument =>
                StatusCodes.Status400BadRequest,

            TripMate.Application.Features.Traveler.Profile.Common.TravelerProfileErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,

            TripMate.Application.Features.Traveler.Profile.Common.TravelerProfileErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,


            TripMate.Application.Features.Admin.AuditLogs.Common.AuditLogErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,

            TripMate.Application.Features.Admin.AuditLogs.Common.AuditLogErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,

            TripMate.Application.Features.Admin.SystemConfigs.Common.AlgorithmConfigErrorCodes.NotInitialized =>
                StatusCodes.Status503ServiceUnavailable,

            TripMate.Application.Features.Admin.SystemConfigs.Common.AlgorithmConfigErrorCodes.AuditUnavailable =>
                StatusCodes.Status503ServiceUnavailable,

            TripMate.Application.Features.Admin.SystemConfigs.Common.AlgorithmConfigErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,

            TripMate.Application.Features.Admin.SystemConfigs.Common.AlgorithmConfigErrorCodes.InvalidValue =>
                StatusCodes.Status422UnprocessableEntity,

            TripMate.Application.Features.Admin.ActiveTrips.GetList.ActiveTripErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,

            TripMate.Application.Features.Admin.ActiveTrips.GetList.ActiveTripErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,

            LandingContentErrorCodes.Forbidden => StatusCodes.Status403Forbidden,
            LandingContentErrorCodes.NotInitialized => StatusCodes.Status503ServiceUnavailable,
            LandingContentErrorCodes.StaleVersion => StatusCodes.Status409Conflict,
            LandingContentErrorCodes.InvalidContent => StatusCodes.Status422UnprocessableEntity,
            LandingContentErrorCodes.VersionNotFound => StatusCodes.Status404NotFound,

            PublicLandingContentErrorCodes.NotAvailable => StatusCodes.Status503ServiceUnavailable,

            TripMate.Application.Features.Admin.StatisticalReports.Common.StatisticalReportErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Admin.StatisticalReports.Common.StatisticalReportErrorCodes.PeriodNotClosed =>
                StatusCodes.Status422UnprocessableEntity,
            TripMate.Application.Features.Admin.StatisticalReports.Common.StatisticalReportErrorCodes.InvalidCriteria or
                TripMate.Application.Features.Admin.StatisticalReports.Common.StatisticalReportErrorCodes.UnsupportedScope =>
                StatusCodes.Status400BadRequest,

            TripMate.Application.Features.Admin.TourOperatorApplications.Common.TourOperatorApplicationErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,

            TripMate.Application.Features.Admin.TourOperatorApplications.Common.TourOperatorApplicationErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,

            TripMate.Application.Features.Admin.TourOperatorApplications.Common.TourOperatorApplicationErrorCodes.NotPending =>
                StatusCodes.Status409Conflict,

            TripMate.Application.Features.Admin.TourOperatorApplications.Common.TourOperatorApplicationErrorCodes.WrongRole =>
                StatusCodes.Status422UnprocessableEntity,

            TripMate.Application.Features.Admin.TourOperatorApplications.Common.TourOperatorApplicationErrorCodes.Incomplete =>
                StatusCodes.Status422UnprocessableEntity,

            TripMate.Application.Features.Admin.TourOperatorApplications.Common.TourOperatorApplicationErrorCodes.DocumentInvalid =>
                StatusCodes.Status422UnprocessableEntity,

            UserAdministrationErrorCodes.Forbidden or UserAdministrationErrorCodes.ProtectedAdministrator =>
                StatusCodes.Status403Forbidden,

            UserAdministrationErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,

            UserAdministrationErrorCodes.NotLocked
                or UserAdministrationErrorCodes.LockRecoveryStateMissing
                or UserAdministrationErrorCodes.IdempotencyKeyPayloadMismatch =>
                StatusCodes.Status409Conflict,

            TripMate.Application.Features.Admin.TourOperatorApplications.Common.TourOperatorApplicationErrorCodes.RejectionReasonRequired =>
                StatusCodes.Status422UnprocessableEntity,

            TripMate.Application.Features.Admin.TourOperatorApplications.Common.TourOperatorApplicationErrorCodes.RejectionReasonTooLong =>
                StatusCodes.Status422UnprocessableEntity,

            TripMate.Application.Features.PointsOfInterest.Management.ManagedPoiErrors.AccessRequired =>
                StatusCodes.Status403Forbidden,

            TripMate.Application.Features.PointsOfInterest.Management.ManagedPoiErrors.InvalidQuery or
                TripMate.Application.Features.PointsOfInterest.Management.ManagedPoiErrors.CategoryNotFound =>
                StatusCodes.Status400BadRequest,

            PoiErrorCodes.AdminAccessRequired =>
                StatusCodes.Status403Forbidden,

            PoiErrorCodes.ReferenceNotFound =>
                StatusCodes.Status404NotFound,

            PoiErrorCodes.PossibleDuplicate =>
                StatusCodes.Status409Conflict,

            PoiErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,
            PoiErrorCodes.InvalidPhoto or PoiErrorCodes.InvalidCommercialMetadata
                or PoiErrorCodes.InvalidOpeningException =>
                StatusCodes.Status400BadRequest,
            PoiErrorCodes.PhotoStorageUnavailable =>
                StatusCodes.Status503ServiceUnavailable,

            PoiErrorCodes.Inactive or
                PoiErrorCodes.StaleVersion or
                PoiErrorCodes.CategoryChangeBlocked =>
                StatusCodes.Status409Conflict,

            TourErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,

            TripMate.Application.Features.Tours.MarketPrices.TourMarketPriceErrorCodes.AccessRequired =>
                StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Tours.MarketPrices.TourMarketPriceErrorCodes.TourNotFound or
                TripMate.Application.Features.Tours.MarketPrices.TourMarketPriceErrorCodes.ReferenceNotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Tours.MarketPrices.TourMarketPriceErrorCodes.InvalidRequest =>
                StatusCodes.Status400BadRequest,
            TripMate.Application.Features.Tours.MarketPrices.TourMarketPriceErrorCodes.LimitReached =>
                StatusCodes.Status409Conflict,

            CommercialServiceErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,

            CouponErrorCodes.OperatorAccessRequired => StatusCodes.Status403Forbidden,
            CouponErrorCodes.InvalidScope => StatusCodes.Status400BadRequest,
            CouponErrorCodes.TourNotFound => StatusCodes.Status404NotFound,
            CouponErrorCodes.TourNotOwned => StatusCodes.Status403Forbidden,
            CouponErrorCodes.TourNotEligible => StatusCodes.Status422UnprocessableEntity,
            CouponErrorCodes.CodeConflict => StatusCodes.Status409Conflict,
            CouponErrorCodes.NotFound => StatusCodes.Status404NotFound,
            CouponErrorCodes.InvalidState => StatusCodes.Status409Conflict,
            CouponErrorCodes.UsageConflict => StatusCodes.Status409Conflict,

            OperatorTourErrorCodes.AccessRequired => StatusCodes.Status403Forbidden,
            OperatorTourErrorCodes.AdminAccessRequired => StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Operator.Profile.Common.OperatorProfileErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Operator.Profile.Common.OperatorProfileErrorCodes.RequestInvalid =>
                StatusCodes.Status400BadRequest,
            TripMate.Application.Features.Operator.Profile.Common.OperatorProfileErrorCodes.Unavailable =>
                StatusCodes.Status503ServiceUnavailable,
            TripMate.Application.Features.Operator.Revenue.Common.OperatorRevenueErrorCodes.InvalidGranularity =>
                StatusCodes.Status400BadRequest,
            TripMate.Application.Features.Operator.Revenue.Common.OperatorRevenueErrorCodes.InvalidDateRange =>
                StatusCodes.Status400BadRequest,

            TripMate.Application.Features.Operator.Payouts.Common.OperatorPayoutErrorCodes.OperatorNotApproved =>
                StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Operator.Payouts.Common.OperatorPayoutErrorCodes.ValidationRequiredField =>
                StatusCodes.Status400BadRequest,

            // DAILY-PAYOUT-TRANSFER (UC-72/UC-73). Previously unmapped, falling through to the
            // generic 400 default below for every one of these codes, including Forbidden and
            // BatchNotFound — this is the gap FE spec Open question 5 was asking about.
            TripMate.Application.Features.Payouts.DailySettlement.DailyPayoutErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Payouts.DailySettlement.DailyPayoutErrorCodes.BatchNotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Payouts.DailySettlement.DailyPayoutErrorCodes.NotFailed =>
                StatusCodes.Status409Conflict,
            TripMate.Application.Features.Payouts.DailySettlement.DailyPayoutErrorCodes.ResolutionReasonRequired =>
                StatusCodes.Status400BadRequest,
            TripMate.Application.Features.Payouts.DailySettlement.DailyPayoutErrorCodes.OperatorHasOutstandingDebt =>
                StatusCodes.Status409Conflict,
            TripMate.Application.Features.Payouts.DailySettlement.DailyPayoutErrorCodes.OperatorNotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Payouts.DailySettlement.DailyPayoutErrorCodes.OperatorNotLocked =>
                StatusCodes.Status409Conflict,
            TripMate.Application.Features.Payouts.DailySettlement.DailyPayoutErrorCodes.RetryBlockedOperatorLocked =>
                StatusCodes.Status409Conflict,
            TripMate.Application.Features.Payouts.DailySettlement.DailyPayoutErrorCodes.RetryBlockedMissingBankAccount =>
                StatusCodes.Status409Conflict,

            TripMate.Application.Features.Operator.Revenue.Exports.Common.RevenueExportErrorCodes.ValidationFailed =>
                StatusCodes.Status400BadRequest,
            TripMate.Application.Features.Operator.Revenue.Exports.Common.RevenueExportErrorCodes.AccessRequired =>
                StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Operator.Revenue.Exports.Common.RevenueExportErrorCodes.NoRecords =>
                StatusCodes.Status422UnprocessableEntity,
            TripMate.Application.Features.Operator.Revenue.Exports.Common.RevenueExportErrorCodes.GenerationFailed =>
                StatusCodes.Status500InternalServerError,
            TripMate.Application.Features.Operator.Revenue.Exports.Common.RevenueExportErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,
            OperatorTourErrorCodes.PoiNotFound or OperatorTourErrorCodes.CategoryNotFound or
                OperatorTourErrorCodes.DestinationNotFound or
                OperatorTourErrorCodes.TourNotFound or OperatorTourErrorCodes.CancellationPolicyUnavailable =>
                StatusCodes.Status404NotFound,
            OperatorTourErrorCodes.IdempotencyKeyPayloadMismatch => StatusCodes.Status409Conflict,
            OperatorTourErrorCodes.InvalidState => StatusCodes.Status409Conflict,
            OperatorTourErrorCodes.DuplicateDeparture => StatusCodes.Status409Conflict,
            OperatorTourErrorCodes.EditLocked => StatusCodes.Status409Conflict,
            OperatorTourErrorCodes.ReviewPrerequisitesMissing => StatusCodes.Status422UnprocessableEntity,
            OperatorTourErrorCodes.DepartureItineraryMismatch => StatusCodes.Status422UnprocessableEntity,
            OperatorTourErrorCodes.ReviewChecklistIncomplete => StatusCodes.Status400BadRequest,
            OperatorTourErrorCodes.RejectionReasonInvalid => StatusCodes.Status422UnprocessableEntity,

            // TM-82 §7: draft-version error codes with their own HTTP statuses, distinct from the
            // pre-existing UC-60/UC-61 codes above.
            OperatorTourErrorCodes.PendingChangeNotFound => StatusCodes.Status404NotFound,
            OperatorTourErrorCodes.ScheduleHasActiveBookings => StatusCodes.Status409Conflict,
            OperatorTourErrorCodes.ScheduleTimeLockedBySoldSlots => StatusCodes.Status409Conflict,
            OperatorTourErrorCodes.ScheduleNotOwnedByTour => StatusCodes.Status400BadRequest,
            OperatorTourErrorCodes.InvalidScheduleDate => StatusCodes.Status400BadRequest,
            OperatorTourErrorCodes.PendingChangeReviewPrerequisitesMissing => StatusCodes.Status400BadRequest,
            OperatorTourErrorCodes.PendingChangeRejectionReasonInvalid => StatusCodes.Status400BadRequest,

            EmergencyTourErrorCodes.NotFound => StatusCodes.Status404NotFound,
            EmergencyTourErrorCodes.Forbidden => StatusCodes.Status403Forbidden,
            EmergencyTourErrorCodes.InvalidRequest => StatusCodes.Status400BadRequest,
            EmergencyTourErrorCodes.AlreadyCompleted => StatusCodes.Status422UnprocessableEntity,
            EmergencyTourErrorCodes.AlreadyTerminal or
                EmergencyTourErrorCodes.ConcurrentStateChanged or
                EmergencyTourErrorCodes.WrongActionWindow or
                EmergencyTourErrorCodes.EvidenceNotPending or
                EmergencyTourErrorCodes.EvidenceStale or
                EmergencyTourErrorCodes.TripSessionLinkUnverified or
                EmergencyTourErrorCodes.IdempotencyPayloadMismatch => StatusCodes.Status409Conflict,

            TripMate.Application.Features.Operator.WeatherSafetyReviews.WeatherSafetyReviewErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Operator.WeatherSafetyReviews.WeatherSafetyReviewErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Operator.WeatherSafetyReviews.WeatherSafetyReviewErrorCodes.AlreadyClosed =>
                StatusCodes.Status409Conflict,

            TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.AccessRequired =>
                StatusCodes.Status403Forbidden,
            "tour_booking.contract_acceptance_required" => StatusCodes.Status409Conflict,
            TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.ScheduleNotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.BookingNotFound or
                TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.EmergencyStatusNotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.VoucherNotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.ScheduleNotOpen or
                TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.BookingCutoffReached or
                TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.OperatorBookingsSuspended or
                TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.InsufficientCapacity or
                TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.VoucherUsageLimitReached or
                TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.TooManyUnpaidBookings or
                TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.IdempotencyKeyPayloadMismatch =>
                StatusCodes.Status409Conflict,
            TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.DepositNotEligible =>
                StatusCodes.Status422UnprocessableEntity,
            TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.VoucherNotEligible or
                TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.VoucherMinimumNotMet or
                TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.ParticipantsRequired or
                TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.TourItineraryNotBookable =>
                StatusCodes.Status422UnprocessableEntity,
            TripMate.Application.Features.Traveler.Bookings.Common.TourBookingErrorCodes.IdempotencyKeyRequired =>
                StatusCodes.Status400BadRequest,

            PartialRefundProposalErrorCodes.Unauthorized => StatusCodes.Status401Unauthorized,
            PartialRefundProposalErrorCodes.NotFound => StatusCodes.Status404NotFound,
            PartialRefundProposalErrorCodes.Forbidden => StatusCodes.Status403Forbidden,
            PartialRefundProposalErrorCodes.ResponseClosed => StatusCodes.Status409Conflict,

            BookingCancellationErrorCodes.Unauthorized => StatusCodes.Status401Unauthorized,
            BookingCancellationErrorCodes.NotFound => StatusCodes.Status404NotFound,
            BookingCancellationErrorCodes.Forbidden => StatusCodes.Status403Forbidden,
            BookingCancellationErrorCodes.InvalidState or
                BookingCancellationErrorCodes.PaymentNotRefundable or
                BookingCancellationErrorCodes.IdempotencyPayloadMismatch or
                BookingCancellationErrorCodes.RefundInvalidState or
                BookingCancellationErrorCodes.RefundManualReviewRequired => StatusCodes.Status409Conflict,
            BookingCancellationErrorCodes.WindowClosed => StatusCodes.Status422UnprocessableEntity,
            BookingCancellationErrorCodes.PartialUnavailable => StatusCodes.Status409Conflict,
            TripMate.Application.Features.Traveler.Bookings.Participants.BookingParticipantErrorCodes.AccessRequired
                => StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Traveler.Bookings.Participants.BookingParticipantErrorCodes.NotFound
                => StatusCodes.Status404NotFound,
            TripMate.Application.Features.Traveler.Bookings.Participants.BookingParticipantErrorCodes.EditClosed
                => StatusCodes.Status409Conflict,
            TripMate.Application.Features.Traveler.Bookings.Participants.BookingParticipantErrorCodes.InvalidInput
                => StatusCodes.Status400BadRequest,
            BookingCancellationErrorCodes.PartialParticipantInvalid or
                BookingCancellationErrorCodes.PartialCoversAllParticipants or
                BookingCancellationErrorCodes.PartialLeavesNoAdult => StatusCodes.Status422UnprocessableEntity,
            BookingCancellationErrorCodes.ReasonRequired => StatusCodes.Status422UnprocessableEntity,
            BookingCancellationErrorCodes.ConfirmationRequired => StatusCodes.Status422UnprocessableEntity,
            BookingCancellationErrorCodes.PolicyUnavailable => StatusCodes.Status503ServiceUnavailable,
            BookingCancellationErrorCodes.ConcurrentRetryExhausted => StatusCodes.Status503ServiceUnavailable,

            RefundConfirmationErrorCodes.OperatorNotOwner => StatusCodes.Status403Forbidden,
            RefundConfirmationErrorCodes.RequestNotPending or
                RefundConfirmationErrorCodes.StatusPersistFailed => StatusCodes.Status409Conflict,
            RefundConfirmationErrorCodes.ReturnReferenceRequired => StatusCodes.Status400BadRequest,

            PostTripComplaintErrorCodes.Unauthorized => StatusCodes.Status401Unauthorized,
            // PostTripComplaintErrorCodes.NotFound shares "complaint.not_found" with PartialRefundProposalErrorCodes.NotFound above.
            PostTripComplaintErrorCodes.Ineligible => StatusCodes.Status422UnprocessableEntity,
            PostTripComplaintErrorCodes.Duplicate => StatusCodes.Status409Conflict,
            PostTripComplaintErrorCodes.IdempotencyKeyPayloadMismatch => StatusCodes.Status409Conflict,
            PostTripComplaintErrorCodes.EvidenceLimit or PostTripComplaintErrorCodes.EvidenceType or
                PostTripComplaintErrorCodes.InvalidInput => StatusCodes.Status422UnprocessableEntity,
            PostTripComplaintErrorCodes.StorageUnavailable => StatusCodes.Status503ServiceUnavailable,

            TripMate.Application.Features.Operator.PostTripComplaints.Common.OperatorPostTripComplaintErrorCodes.Unauthorized =>
                StatusCodes.Status401Unauthorized,
            TripMate.Application.Features.Operator.PostTripComplaints.Common.OperatorPostTripComplaintErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Operator.PostTripComplaints.Common.OperatorPostTripComplaintErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Operator.PostTripComplaints.Common.OperatorPostTripComplaintErrorCodes.ResponseClosed or
                TripMate.Application.Features.Operator.PostTripComplaints.Common.OperatorPostTripComplaintErrorCodes.IdempotencyMismatch =>
                StatusCodes.Status409Conflict,
            TripMate.Application.Features.Operator.PostTripComplaints.Common.OperatorPostTripComplaintErrorCodes.AmountExceedsRefundable or
                TripMate.Application.Features.Operator.PostTripComplaints.Common.OperatorPostTripComplaintErrorCodes.ProposalReasonRequired or
                TripMate.Application.Features.Operator.PostTripComplaints.Common.OperatorPostTripComplaintErrorCodes.RejectionReasonRequired or
                TripMate.Application.Features.Operator.PostTripComplaints.Common.OperatorPostTripComplaintErrorCodes.RefundUnavailable =>
                StatusCodes.Status422UnprocessableEntity,
            TripMate.Application.Features.Operator.PostTripComplaints.Common.OperatorPostTripComplaintErrorCodes.InvalidFilter =>
                StatusCodes.Status400BadRequest,

            TripMate.Application.Features.Admin.Bookings.Common.PlatformBookingErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Admin.Bookings.Common.PlatformBookingErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Admin.Bookings.Common.PlatformBookingErrorCodes.InvalidDateRange =>
                StatusCodes.Status400BadRequest,

            TripMate.Application.Features.Operator.Bookings.Common.OperatorBookingErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Operator.Bookings.Common.OperatorBookingErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Operator.Bookings.Common.OperatorBookingErrorCodes.InvalidFilter or
                TripMate.Application.Features.Operator.Bookings.Common.OperatorBookingErrorCodes.InvalidDateRange =>
                StatusCodes.Status400BadRequest,

            CheckInErrorCodes.Unauthorized =>
                StatusCodes.Status401Unauthorized,
            CheckInErrorCodes.Forbidden or
                CheckInErrorCodes.ScheduleForbidden =>
                StatusCodes.Status403Forbidden,
            CheckInErrorCodes.ScheduleNotFound or
                CheckInErrorCodes.TicketNotFound or
                CheckInErrorCodes.ParticipantNotFound =>
                StatusCodes.Status404NotFound,
            CheckInErrorCodes.InvalidInput or
                CheckInErrorCodes.InvalidQr =>
                StatusCodes.Status400BadRequest,
            CheckInErrorCodes.DepartureNotToday or
                CheckInErrorCodes.WrongSchedule or
                CheckInErrorCodes.BookingCancelled or
                CheckInErrorCodes.BookingNotConfirmed or
                CheckInErrorCodes.AlreadyUsed or
                CheckInErrorCodes.TicketInvalid or
                CheckInErrorCodes.TicketNotScanned =>
                StatusCodes.Status409Conflict,

            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.ItineraryNotFound =>
                StatusCodes.Status404NotFound,

            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.GroupNotFound =>
                StatusCodes.Status404NotFound,

            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.HostPermissionRequired =>
                StatusCodes.Status403Forbidden,

            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.ActiveMembershipRequired =>
                StatusCodes.Status403Forbidden,

            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.IdempotencyKeyPayloadMismatch or
                TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.TripAlreadyGrouped =>
                StatusCodes.Status409Conflict,

            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.AlreadyActiveMember =>
                StatusCodes.Status409Conflict,

            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.MemberListInconsistent =>
                StatusCodes.Status500InternalServerError,

            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.ConcurrentRetryExhausted =>
                StatusCodes.Status503ServiceUnavailable,

            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.GroupClosed or
                TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.DissolutionRestricted or
                TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.AlreadyLeft or
                TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.MemberNotActive =>
                StatusCodes.Status409Conflict,

            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.MessageNotFound =>
                StatusCodes.Status404NotFound,

            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.InvalidMessageType or
            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.InvalidMessageContent or
            TripMate.Application.Features.TravelGroups.Common.TravelGroupErrorCodes.InvalidPollOptions =>
                StatusCodes.Status400BadRequest,

            TripMate.Application.Features.Notifications.MarkRead.NotificationErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,

            TripMate.Application.Features.Scheduling.GetInput.GetSchedulingRequestInputQuery.NotFoundCode =>
                StatusCodes.Status404NotFound,

            TripMate.Application.Features.Trips.Common.TripErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,

            TripMate.Application.Features.Trips.Common.TripErrorCodes.AccessDenied =>
                StatusCodes.Status403Forbidden,

            TripMate.Application.Features.Trips.Common.TripErrorCodes.LodgingUnavailable
                or TripMate.Application.Features.Trips.Common.TripErrorCodes.PlaceUsedOnAnotherDay =>
                StatusCodes.Status422UnprocessableEntity,

            SchedulingErrorCodes.IdempotencyKeyPayloadMismatch =>
                StatusCodes.Status409Conflict,

            SchedulingErrorCodes.ConstraintsInfeasible =>
                StatusCodes.Status422UnprocessableEntity,

            SchedulingErrorCodes.MandatoryFoodNotAllowed =>
                StatusCodes.Status422UnprocessableEntity,

            TripMate.Application.Features.PointsOfInterest.ExternalReviews.ExternalReviewErrorCodes.PoiNotFound
                or TripMate.Application.Features.PointsOfInterest.ExternalReviews.ExternalReviewErrorCodes.ReviewNotFound =>
                StatusCodes.Status404NotFound,

            TripMate.Application.Features.PointsOfInterest.ExternalReviews.ExternalReviewErrorCodes.TranslationUnavailable =>
                StatusCodes.Status503ServiceUnavailable,

            TicketErrorCodes.Unauthorized =>
                StatusCodes.Status401Unauthorized,

            TicketErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,

            TicketErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,

            TicketErrorCodes.BookingNotConfirmed
                or TicketErrorCodes.NotIssued
                or TicketErrorCodes.NotRefreshable =>
                StatusCodes.Status409Conflict,

            TripHistoryErrorCodes.Unauthorized =>
                StatusCodes.Status401Unauthorized,

            TripHistoryErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,

            TripHistoryErrorCodes.RecordNotFound =>
                StatusCodes.Status404NotFound,

            TripReviewErrorCodes.Unauthorized =>
                StatusCodes.Status401Unauthorized,

            TripReviewErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,

            TripReviewErrorCodes.BookingNotFound =>
                StatusCodes.Status404NotFound,

            TripReviewErrorCodes.Duplicate or
            TripReviewErrorCodes.StaleVersion or
            TripReviewErrorCodes.EditExpired or
            TripReviewErrorCodes.BookingNotCompleted or
            TripReviewErrorCodes.InconsistentContext or
            TripReviewErrorCodes.LegacyConflict =>
                StatusCodes.Status409Conflict,

            TripReviewErrorCodes.UnsupportedSubject =>
                StatusCodes.Status409Conflict,

            TripReviewErrorCodes.PolicyRejected =>
                StatusCodes.Status400BadRequest,

            TripReviewErrorCodes.PolicyUnavailable =>
                StatusCodes.Status503ServiceUnavailable,

            TripReviewErrorCodes.BodyTooLarge =>
                StatusCodes.Status413PayloadTooLarge,

            TripReviewErrorCodes.UnsupportedMediaType =>
                StatusCodes.Status415UnsupportedMediaType,

            TripReviewErrorCodes.StorageUnavailable =>
                StatusCodes.Status503ServiceUnavailable,

            SchedulingErrorCodes.GenerationCooldown or SchedulingErrorCodes.GenerationRateLimited =>
                StatusCodes.Status429TooManyRequests,

            SchedulingErrorCodes.GenerationContended => StatusCodes.Status409Conflict,

            SchedulingErrorCodes.RoutingProviderUnavailable
                or SchedulingErrorCodes.GenerationTemporarilyUnavailable
                or SchedulingErrorCodes.GenerationRateLimiterUnavailable
                or SchedulingErrorCodes.GenerationTimedOut
                or TripMate.Application.Features.Itineraries.Common.ItineraryErrorCodes.GenerationTimedOut =>
                StatusCodes.Status503ServiceUnavailable,

            FeedbackErrorCodes.PoiNotFound or FeedbackErrorCodes.ItineraryNotFound =>
                StatusCodes.Status404NotFound,

            FeedbackErrorCodes.EventTokenConflict =>
                StatusCodes.Status409Conflict,

            FeedbackErrorCodes.ContextMismatch =>
                StatusCodes.Status422UnprocessableEntity,

            TourMediaErrorCodes.OperatorAccessRequired => StatusCodes.Status403Forbidden,
            TourMediaErrorCodes.TourNotFound or TourMediaErrorCodes.TourMediaNotFound => StatusCodes.Status404NotFound,
            TourMediaErrorCodes.TourMediaChangeLocked or TourMediaErrorCodes.InvalidCompleteOrder or
                TourMediaErrorCodes.ActiveImageLimitReached or TourMediaErrorCodes.ActivePrimaryAlreadyExists or
                TourMediaErrorCodes.IdempotencyKeyPayloadMismatch => StatusCodes.Status409Conflict,
            TourMediaErrorCodes.ProviderUnavailable or TourMediaErrorCodes.ProviderRejected =>
                StatusCodes.Status503ServiceUnavailable,
            TourMediaErrorCodes.PersistenceFailed => StatusCodes.Status500InternalServerError,

            TripMate.Application.Features.Itineraries.Common.ItineraryErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,

            TripMate.Application.Features.Itineraries.Common.ItineraryErrorCodes.AccessDenied =>
                StatusCodes.Status403Forbidden,

            TripMate.Application.Features.Itineraries.Common.ItineraryErrorCodes.OwnerPermissionRequired =>
                StatusCodes.Status403Forbidden,

            TripMate.Application.Features.Itineraries.Common.ItineraryErrorCodes.IdempotencyKeyPayloadMismatch or
            TripMate.Application.Features.Itineraries.Common.ItineraryErrorCodes.VersionChanged =>
                StatusCodes.Status409Conflict,

            TripMate.Application.Features.Itineraries.Common.ItineraryErrorCodes.InvalidState =>
                StatusCodes.Status422UnprocessableEntity,

            TripMate.Application.Features.Itineraries.Common.ItineraryErrorCodes.ConstraintsInfeasible =>
                StatusCodes.Status422UnprocessableEntity,

            TripMate.Application.Features.Itineraries.Common.ItineraryErrorCodes.StopInfeasible =>
                StatusCodes.Status422UnprocessableEntity,

            TripMate.Application.Features.Itineraries.Common.ItineraryErrorCodes.NavigationInProgress =>
                StatusCodes.Status409Conflict,

            TripMate.Application.Features.Itineraries.Common.ItineraryErrorCodes.NoAlternative =>
                StatusCodes.Status422UnprocessableEntity,

            TripMate.Application.Features.Traveler.Preferences.Common.TravelerPreferenceErrors.Forbidden =>
                StatusCodes.Status403Forbidden,

            OfflineSyncErrorCodes.BatchTooLarge => StatusCodes.Status400BadRequest,
            OfflineSyncErrorCodes.BatchIdConflict => StatusCodes.Status409Conflict,
            OfflineSyncErrorCodes.ConflictNotFound => StatusCodes.Status404NotFound,

            NavigationErrorCodes.AccessDenied => StatusCodes.Status403Forbidden,
            NavigationErrorCodes.SessionNotFound => StatusCodes.Status404NotFound,
            NavigationErrorCodes.ItineraryNotActive
                or NavigationErrorCodes.OutsideTripWindow
                or NavigationErrorCodes.ActiveSessionExists
                or NavigationErrorCodes.IdempotencyKeyPayloadMismatch
                or NavigationErrorCodes.ItemAlreadyReached
                or NavigationErrorCodes.TripAlreadyFinished
                or NavigationErrorCodes.SessionCompleted
                or NavigationErrorCodes.SessionInterrupted => StatusCodes.Status409Conflict,
            NavigationErrorCodes.NoNavigableItems
                or NavigationErrorCodes.ItineraryScheduleIncomplete
                or NavigationErrorCodes.ItemNotNavigable => StatusCodes.Status422UnprocessableEntity,

            TripAlertErrorCodes.AccessDenied => StatusCodes.Status403Forbidden,
            TripAlertErrorCodes.NotFound => StatusCodes.Status404NotFound,
            TripAlertErrorCodes.SessionCompleted
                or TripAlertErrorCodes.EventPayloadMismatch => StatusCodes.Status409Conflict,
            TripAlertErrorCodes.TargetNotNavigable
                or TripAlertErrorCodes.TargetAlreadyReached => StatusCodes.Status422UnprocessableEntity,
            TripAlertErrorCodes.DeviationCooldown => StatusCodes.Status429TooManyRequests,

            ReroutingErrorCodes.NotFound => StatusCodes.Status404NotFound,
            ReroutingErrorCodes.ProposalExpired
                or ReroutingErrorCodes.ProposalClosed
                or ReroutingErrorCodes.ProposalInfeasible => StatusCodes.Status409Conflict,

            PaymentErrorCodes.AccessDenied => StatusCodes.Status403Forbidden,
            PaymentErrorCodes.PaymentNotFound => StatusCodes.Status404NotFound,
            PaymentErrorCodes.PaymentMockDisabled => StatusCodes.Status404NotFound,
            PaymentErrorCodes.PaymentBookingNotEligible
                or PaymentErrorCodes.PaymentBookingExpired
                or PaymentErrorCodes.PaymentBookingCutoffReached
                or PaymentErrorCodes.PaymentBalanceDeadlinePassed => StatusCodes.Status409Conflict,
            PaymentErrorCodes.PaymentGatewayUnavailable => StatusCodes.Status503ServiceUnavailable,
            PaymentErrorCodes.PaymentReconciliationRequired => StatusCodes.Status409Conflict,
            PaymentErrorCodes.PaymentCallbackInvalid => StatusCodes.Status400BadRequest,

            TripMate.Application.Features.Traveler.Invoices.Common.InvoiceErrorCodes.Unauthorized =>
                StatusCodes.Status401Unauthorized,
            TripMate.Application.Features.Traveler.Invoices.Common.InvoiceErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Traveler.Invoices.Common.InvoiceErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Traveler.Invoices.Common.InvoiceErrorCodes.NotAvailable =>
                StatusCodes.Status409Conflict,
            TripMate.Application.Features.Traveler.Invoices.Common.InvoiceErrorCodes.RecipientEmailMissing =>
                StatusCodes.Status422UnprocessableEntity,
            TripMate.Application.Features.Traveler.Invoices.Common.InvoiceErrorCodes.EmailCooldown =>
                StatusCodes.Status429TooManyRequests,
            TripMate.Application.Features.Traveler.Invoices.Common.InvoiceErrorCodes.EmailDeliveryFailed =>
                StatusCodes.Status503ServiceUnavailable,

            TripMate.Application.Features.Operator.PaymentChannels.Common.PaymentChannelErrorCodes.Forbidden =>
                StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Operator.PaymentChannels.Common.PaymentChannelErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Operator.PaymentChannels.Common.PaymentChannelErrorCodes.ValidationFailed =>
                StatusCodes.Status400BadRequest,
            TripMate.Application.Features.Operator.PaymentChannels.Common.PaymentChannelErrorCodes.CredentialsMissing =>
                StatusCodes.Status400BadRequest,
            TripMate.Application.Features.Operator.PaymentChannels.Common.PaymentChannelErrorCodes.CredentialReconciliationRequired or
                TripMate.Application.Features.Operator.PaymentChannels.Common.PaymentChannelErrorCodes.VerificationFailed =>
                StatusCodes.Status422UnprocessableEntity,
            TripMate.Application.Features.Operator.PaymentChannels.Common.PaymentChannelErrorCodes.InvalidState
                or TripMate.Application.Features.Operator.PaymentChannels.Common.PaymentChannelErrorCodes.VersionConflict
                or TripMate.Application.Features.Operator.PaymentChannels.Common.PaymentChannelErrorCodes.MerchantInUse
                or TripMate.Application.Features.Operator.PaymentChannels.Common.PaymentChannelErrorCodes.IdempotencyMismatch =>
                StatusCodes.Status409Conflict,

            TourRecommendationErrorCodes.InterestTagsRequired =>
                StatusCodes.Status422UnprocessableEntity,

            // Direct Commission Statements (Tasks 17–18)
            "commission.forbidden" => StatusCodes.Status403Forbidden,
            "commission.not_found" => StatusCodes.Status404NotFound,
            "commission.duplicate_period"
                or "commission.invalid_state"
                or "commission.payment_conflict"
                or "commission.payment_in_progress"
                or "commission.payment_gateway_changed"
                or "commission.payment_link_exists" => StatusCodes.Status409Conflict,
            "commission.payment_callback_invalid" or "commission.invalid_query" => StatusCodes.Status400BadRequest,
            "commission.mock_disabled" => StatusCodes.Status403Forbidden,
            "commission.no_eligible_base"
                or "commission.invalid_operator"
                or "commission.invalid_period" => StatusCodes.Status422UnprocessableEntity,
            "commission.payment_gateway_unavailable" => StatusCodes.Status503ServiceUnavailable,

            // Direct Operator Refund (Tasks 12–14a)
            TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.StorageUnavailable =>
                StatusCodes.Status503ServiceUnavailable,
            TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.NotFound =>
                StatusCodes.Status404NotFound,
            TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.AccessDenied
                or TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.Unauthorized =>
                StatusCodes.Status403Forbidden,
            TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.InvalidState
                or TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.VersionConflict
                or TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.ResponseWindowClosed
                or TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.DuplicateSource
                or TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.CapExceeded =>
                StatusCodes.Status409Conflict,
            TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.ValidationFailed
                or TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.RecipientRequired
                or TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.EvidenceInvalid
                or TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.AmountInvalid
                or TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.TransferFutureDate
                or TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.MissingEvidence
                or TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.EvidenceNotOwnedByCase
                or TripMate.Application.Features.Bookings.DirectRefunds.Common.DirectRefundErrorCodes.TooManyEvidences =>
                StatusCodes.Status422UnprocessableEntity,

            _ => StatusCodes.Status400BadRequest,
        };

        var extensions = new Dictionary<string, object?>(
            result.ErrorMetadata)
        {
            ["errorCode"] = result.ErrorCode,
        };

        if (statusCode == StatusCodes.Status429TooManyRequests
            && result.ErrorMetadata.TryGetValue("retryAfterSeconds", out object? retryAfter)
            && retryAfter is int retryAfterSeconds)
        {
            Response.Headers.RetryAfter = retryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (result.ErrorCode == NavigationErrorCodes.ActiveSessionExists
            && result.ErrorMetadata.TryGetValue(
                NavigationErrorMetadata.ActiveSessionLocation,
                out var activeLocation)
            && activeLocation is string location)
        {
            Response.Headers.Location = location;
        }

        return Problem(
            title: result.ErrorMessage,
            statusCode: statusCode,
            extensions: extensions);
    }
}
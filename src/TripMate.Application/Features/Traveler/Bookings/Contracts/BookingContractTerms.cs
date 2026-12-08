using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Traveler.Bookings.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Traveler.Bookings.Contracts;

public sealed record BookingContractPreview(string VersionId, string AcceptanceToken, JsonElement Details);

internal sealed record BookingContractTerms(
    string VersionId, string TourId, string ScheduleId, string OperatorId, string Title,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Currency, int Quantity,
    string PaymentPlan, decimal Subtotal, decimal Discount, decimal Total,
    decimal? Deposit, decimal Balance, DateTimeOffset? BalanceDueAt, string? VoucherCode,
    IReadOnlyList<TourBookingPricingLine> PriceLines)
{
    public const string AcceptanceRequired = "tour_booking.contract_acceptance_required";

    public static Task<long?> ReadVersionAsync(IApplicationDbContext db, long operatorId, CancellationToken ct) =>
        db.TourContractVersions.Where(version => version.OperatorUserId == operatorId)
            .OrderByDescending(version => version.Id)
            .Select(version => (long?)version.Id)
            .FirstOrDefaultAsync(ct);

    public static BookingContractTerms Create(
        long versionId, TourSchedule schedule, BookingPaymentPlan plan,
        TourBookingPricingResult pricing, TourBookingDepositQuote deposit) => new(
            versionId.ToString(CultureInfo.InvariantCulture), schedule.TourId.ToString(CultureInfo.InvariantCulture),
            schedule.Id.ToString(CultureInfo.InvariantCulture), schedule.Tour.OperatorUserId.ToString(CultureInfo.InvariantCulture),
            schedule.Tour.Title, schedule.StartAtUtc.ToUniversalTime(), schedule.EndAtUtc.ToUniversalTime(),
            "VND", pricing.Lines.Sum(line => line.Quantity), plan.ToString(), pricing.SubtotalAmount,
            pricing.DiscountAmount, pricing.TotalAmount, plan == BookingPaymentPlan.Deposit ? deposit.DepositAmount : null,
            plan == BookingPaymentPlan.Deposit ? deposit.BalanceAmount : 0m,
            plan == BookingPaymentPlan.Deposit ? deposit.BalanceDueAtUtc : null,
            pricing.AppliedVoucherCode, pricing.Lines.OrderBy(line => line.ParticipantType).ToArray());

    public string Serialize() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    public string CreateToken(long travelerId, IPiiProtector protector) =>
        protector.Protect(TokenPayload(travelerId));

    public bool Matches(string? token, long travelerId, IPiiProtector protector)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 2048)
            return false;

        try
        {
            return protector.Unprotect(token) == TokenPayload(travelerId);
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private string TokenPayload(long travelerId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            FormattableString.Invariant($"traveler-tour-contract:{travelerId}:{Serialize()}"))));
}
using System.Globalization;
using System.Text;

using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Application.Features.Admin.ActiveTrips.GetDetails;

namespace TripMate.Application.Features.Admin.ActiveTrips.Export;

public sealed record ExportActiveTripSummaryQuery(long TripId)
    : IRequest<Result<ExportedTripSummaryDto>>;

public sealed record ExportedTripSummaryDto(
    byte[] Content,
    string ContentType,
    string FileName);

public sealed class ExportActiveTripSummaryQueryHandler(ISender sender)
    : IRequestHandler<ExportActiveTripSummaryQuery, Result<ExportedTripSummaryDto>>
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public async Task<Result<ExportedTripSummaryDto>> Handle(
        ExportActiveTripSummaryQuery request,
        CancellationToken cancellationToken)
    {
        var detailResult = await sender.Send(new GetActiveTripDetailsQuery(request.TripId), cancellationToken);
        if (detailResult.IsFailure)
        {
            return Result.Failure<ExportedTripSummaryDto>(
                detailResult.ErrorCode ?? "active_trip.export_failed",
                detailResult.ErrorMessage ?? "Unable to export trip summary.");
        }

        var detail = detailResult.Value;
        var sb = new StringBuilder();

        sb.AppendLine("[Trip Header]");
        sb.AppendLine("TripCode,TripType,CurrentState,GroupOrTraveler,Destination,StartedAt(UTC+7),CurrentDay,Members,OpenAlerts,LastSyncedAt(UTC+7),BookingCode,BookingStatus,PaymentStatus");
        sb.AppendLine(string.Join(',',
            Csv(detail.TripCode),
            Csv(detail.TripType),
            Csv(detail.CurrentState),
            Csv(detail.GroupOrTraveler),
            Csv(detail.Destination),
            Csv(FormatVn(detail.StartedAtUtc)),
            Csv(detail.CurrentDay?.ToString(CultureInfo.InvariantCulture)),
            Csv(detail.Members.ToString(CultureInfo.InvariantCulture)),
            Csv(detail.OpenAlerts.ToString(CultureInfo.InvariantCulture)),
            Csv(FormatVn(detail.LastSyncedAtUtc)),
            Csv(detail.Booking?.BookingCode),
            Csv(detail.Booking?.Status),
            Csv(detail.Booking?.PaymentStatus)));

        sb.AppendLine();
        sb.AppendLine("[Itinerary Progress]");
        sb.AppendLine("SequenceNo,PoiName,ItemKind,Status,PlannedArrival(UTC+7),PlannedDeparture(UTC+7),StayDurationMinutes");
        foreach (var item in detail.ItineraryProgress)
        {
            sb.AppendLine(string.Join(',',
                Csv(item.SequenceNo.ToString(CultureInfo.InvariantCulture)),
                Csv(item.PoiName),
                Csv(item.ItemKind),
                Csv(item.Status),
                Csv(FormatVn(item.PlannedArrivalUtc)),
                Csv(FormatVn(item.PlannedDepartureUtc)),
                Csv(item.StayDurationMinutes.ToString(CultureInfo.InvariantCulture))));
        }

        sb.AppendLine();
        sb.AppendLine("[Alert & Incident History]");
        sb.AppendLine("IncidentId,IncidentType,WeatherSeverity,Description,DetectedAt(UTC+7),ResolvedAt(UTC+7),ReroutingStatus");
        var reroutingByIncident = detail.ReroutingEvents
            .GroupBy(r => r.IncidentId)
            .ToDictionary(g => g.Key, g => string.Join("; ", g.Select(x => x.Status)));
        foreach (var incident in detail.Incidents)
        {
            reroutingByIncident.TryGetValue(incident.IncidentId, out var reroutingStatus);
            sb.AppendLine(string.Join(',',
                Csv(incident.IncidentId),
                Csv(incident.IncidentType),
                Csv(incident.WeatherEvent?.Severity),
                Csv(incident.Description),
                Csv(FormatVn(incident.DetectedAtUtc)),
                Csv(FormatVn(incident.ResolvedAtUtc)),
                Csv(reroutingStatus)));
        }

        var preamble = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var bytes = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, bytes, preamble.Length, body.Length);

        var safeCode = string.Concat(detail.TripCode.Select(ch => char.IsLetterOrDigit(ch) || ch == '-' ? ch : '_'));
        return Result.Success(new ExportedTripSummaryDto(
            bytes,
            "text/csv; charset=utf-8",
            $"trip-summary-{safeCode}.csv"));
    }

    private static string FormatVn(DateTimeOffset? value) =>
        value.HasValue
            ? value.Value.ToOffset(VietnamOffset).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture)
            : string.Empty;

    private static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sanitized = value;
        if (sanitized[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            sanitized = "'" + sanitized;
        }

        if (sanitized.IndexOfAny([',', '"', '\r', '\n']) >= 0)
        {
            return $"\"{sanitized.Replace("\"", "\"\"")}\"";
        }

        return sanitized;
    }
}

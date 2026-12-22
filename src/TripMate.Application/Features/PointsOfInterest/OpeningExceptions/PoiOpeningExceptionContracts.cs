using System.Text.Json.Serialization;

using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.PointsOfInterest.OpeningExceptions;

/// <summary>A special day of a place (UC-52 batch D, B2).</summary>
public sealed record PoiOpeningExceptionDto(
    DateOnly Date,
    bool IsClosed,
    TimeOnly? OpenTime,
    TimeOnly? CloseTime,
    string? Note)
{
    public static PoiOpeningExceptionDto From(PoiOpeningException exception) =>
        new(exception.Date, exception.IsClosed, exception.OpenTime, exception.CloseTime, exception.Note);
}

/// <summary>The special days of a place from today (Vietnam time) on, oldest first.</summary>
public sealed record PoiOpeningExceptionListDto(IReadOnlyList<PoiOpeningExceptionDto> Items);

public sealed record ListPoiOpeningExceptionsQuery(long PoiId)
    : IRequest<Result<PoiOpeningExceptionListDto>>;

/// <summary>Adds the special day of <see cref="Date"/> or replaces it. Route values are never read from the body.</summary>
public sealed record UpsertPoiOpeningExceptionCommand(
    bool IsClosed,
    TimeOnly? OpenTime,
    TimeOnly? CloseTime,
    string? Note)
    : IRequest<Result<PoiOpeningExceptionListDto>>
{
    [JsonIgnore]
    public long PoiId { get; init; }

    [JsonIgnore]
    public DateOnly Date { get; init; }
}

public sealed record DeletePoiOpeningExceptionCommand(long PoiId, DateOnly Date)
    : IRequest<Result<PoiOpeningExceptionListDto>>;
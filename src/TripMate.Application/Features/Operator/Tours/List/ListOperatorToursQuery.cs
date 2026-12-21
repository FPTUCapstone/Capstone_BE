using MediatR;

using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.Operator.Tours.List;

public sealed record ListOperatorToursQuery(
    string? Status = null,
    int Page = PaginationPolicy.DefaultPage,
    int PageSize = ListOperatorToursQuery.DefaultPageSize,
    string? Search = null,
    string? EffectiveStatus = null)
    : IRequest<Result<OperatorTourListResponse>>
{
    public const int DefaultPageSize = PaginationPolicy.DefaultPageSize;
    public const int MaxPageSize = PaginationPolicy.MaxPageSize;
    public const int MaxSearchLength = 200;
}

public sealed record OperatorTourStatusCountsDto(
    int All,
    int Draft,
    int Pending,
    int Approved,
    int Published,
    int Inactive,
    int Rejected);

public sealed record OperatorTourListItemDto(
    long Id,
    string Title,
    string Status,
    decimal BasePrice,
    int DurationDays,
    int VersionNo,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? NextDepartureAtUtc,
    string Destination)
{
    public int UpcomingDepartureCount { get; init; }

    public int CompletedDepartureCount { get; init; }

    public int TotalDepartureCount { get; init; }

    public DateTimeOffset? PublishedAtUtc { get; init; }

    public string? RejectionReason { get; init; }
}

public sealed record OperatorTourListResponse(
    IReadOnlyList<OperatorTourListItemDto> Items,
    int Page,
    int PageSize,
    int TotalCount)
{
    public int TotalPages => PaginationPolicy.ComputeTotalPages(TotalCount, PageSize);

    public OperatorTourStatusCountsDto? StatusCounts { get; init; }
}
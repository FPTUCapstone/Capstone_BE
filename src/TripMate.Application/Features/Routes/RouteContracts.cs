using System.Text.Json.Serialization;

using MediatR;

using TripMate.Application.Common.Models;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Routes;

public static class RouteErrors
{
    public const string Msg01 = "MSG01";
    public const string Msg126 = "MSG126";
    public const string Msg127 = "MSG127";
    public const string Msg139 = "MSG139";
    public const string Msg141 = "MSG141";
    public const string Msg143 = "MSG143";
    public const string InvalidInput = "Routes.InvalidInput";
    public const string DuplicateSubmission = "Routes.DuplicateSubmission";
    public const string DuplicateRoute = "Routes.DuplicateRoute";
    public const string Required = "This field is required.";
    public const string Forbidden = "You do not have permission to access this function.";
    public const string Unavailable = "TripMate is temporarily unable to process your request. Please check your connection and try again.";
    public const string Created = "Route created successfully.";
    public const string Msg140 = "MSG140";
    public const string Updated = "Route updated successfully.";
    public const string NotFound = "Routes.NotFound";
    public const string StaleVersion = "Routes.StaleVersion";
    public const string NotFoundMessage = "The route was not found.";
    public const string StaleVersionMessage = "The route was changed by someone else. Reload it and try again.";
    public const string DuplicateRouteMessage = "A route with these endpoints and transport mode already exists.";
    public const string AlreadyActiveMessage = "The route is already Active.";
    public const string AlreadyInactiveMessage = "The route is already Inactive.";
    public const string AlreadyActive = "Routes.AlreadyActive";
    public const string AlreadyInactive = "Routes.AlreadyInactive";
    public const string InvalidEndpoints = "Select two different Active points of interest.";
    public const string InvalidNumbers = "Distance and estimated travel time must be positive values.";
}

/// <summary>The route fields shared by Create and Update so both validate with the same rules.</summary>
internal interface IRouteFields
{
    long? FromPoiId { get; }
    long? ToPoiId { get; }
    decimal? DistanceKm { get; }
    int? EstimatedDurationMinutes { get; }
    string? TransportMode { get; }
    string? RouteNote { get; }
}

public sealed record CreateRouteCommand : IRequest<Result<RouteDto>>, IRouteFields
{
    public long? FromPoiId { get; init; }
    public long? ToPoiId { get; init; }
    public decimal? DistanceKm { get; init; }
    public int? EstimatedDurationMinutes { get; init; }
    public string? TransportMode { get; init; }
    public string? RouteNote { get; init; }
    [JsonIgnore] public Guid IdempotencyKey { get; init; }
}

public sealed record RouteDto(long Id, long FromPoiId, long ToPoiId, string FromPoiName,
    string ToPoiName, decimal DistanceKm, int EstimatedDurationMinutes, string TransportMode,
    string Status, string? RouteNote, DateTimeOffset CreatedAtUtc,
    string? MessageCode = null, string? Message = null,
    bool RequiresReview = false, DateTimeOffset? ReviewFlaggedAtUtc = null, string? ReviewFlagReason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ConcurrencyToken = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? ChangedFields = null)
{
    public static RouteDto From(RouteSegment route) => new(route.Id, route.FromPoiId,
        route.ToPoiId, route.FromPoi.Name, route.ToPoi.Name, route.DistanceKm,
        route.EstimatedDurationMinutes, route.TransportMode.ToString(), route.Status.ToString(),
        route.RouteNote, route.CreatedAtUtc,
        RequiresReview: route.RequiresReview,
        ReviewFlaggedAtUtc: route.ReviewFlaggedAtUtc,
        ReviewFlagReason: route.ReviewFlagReason);
}

/// <summary>Full replace of the editable route fields (UC-55). <see cref="Id"/> comes from the URL.</summary>
public sealed record UpdateRouteCommand : IRequest<Result<RouteDto>>, IRouteFields
{
    [JsonIgnore] public long Id { get; init; }
    public long? FromPoiId { get; init; }
    public long? ToPoiId { get; init; }
    public decimal? DistanceKm { get; init; }
    public int? EstimatedDurationMinutes { get; init; }
    public string? TransportMode { get; init; }
    public string? RouteNote { get; init; }
    public string? ConcurrencyToken { get; init; }
}

public sealed record RouteStatusRequest(string? ConcurrencyToken);
public sealed record DeactivateRouteCommand(long Id, string? ConcurrencyToken) : IRequest<Result<RouteDto>>;
public sealed record ActivateRouteCommand(long Id, string? ConcurrencyToken) : IRequest<Result<RouteDto>>;
public sealed record GetRouteQuery(long Id) : IRequest<Result<RouteDto>>;

public sealed record ListRoutesQuery(int Page = 1, int PageSize = 20) : IRequest<Result<RouteListDto>>;
public sealed record RouteListDto(IReadOnlyList<RouteDto> Items, int Page, int PageSize, int TotalCount);
public sealed record RouteOptionsQuery : IRequest<Result<RouteOptionsDto>>;
public sealed record RoutePoiOption(long Id, string Name, decimal Latitude, decimal Longitude);
public sealed record RouteOptionsDto(IReadOnlyList<RoutePoiOption> Pois, IReadOnlyList<string> TransportModes);
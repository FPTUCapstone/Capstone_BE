using FluentValidation;

namespace TripMate.Application.Features.CommercialServices.Nearby;

public sealed class GetNearbyCommercialServicesQueryValidator : AbstractValidator<GetNearbyCommercialServicesQuery>
{
    private const string CoordinatesMessage =
        "Latitude and longitude are both required and must be valid coordinates.";

    public GetNearbyCommercialServicesQueryValidator()
    {
        // One rule per coordinate so every failure carries the same contract code (N1).
        RuleFor(query => query.Latitude)
            .Must(latitude => latitude is >= GetNearbyCommercialServicesQuery.MinLatitude
                and <= GetNearbyCommercialServicesQuery.MaxLatitude)
            .WithErrorCode(GetNearbyCommercialServicesQuery.InvalidCoordinatesCode)
            .WithMessage(CoordinatesMessage);

        RuleFor(query => query.Longitude)
            .Must(longitude => longitude is >= GetNearbyCommercialServicesQuery.MinLongitude
                and <= GetNearbyCommercialServicesQuery.MaxLongitude)
            .WithErrorCode(GetNearbyCommercialServicesQuery.InvalidCoordinatesCode)
            .WithMessage(CoordinatesMessage);

        RuleFor(query => query.RadiusKm)
            .Must(radius => radius is null or > 0m and <= GetNearbyCommercialServicesQuery.MaxRadiusKm)
            .WithMessage($"'{{PropertyName}}' must be greater than 0 and at most {GetNearbyCommercialServicesQuery.MaxRadiusKm} km.");

        RuleFor(query => query.Category)
            .Must(category => category is null
                || GetNearbyCommercialServicesQuery.AllowedCategories.Contains(category, StringComparer.Ordinal))
            .WithMessage(
                $"'{{PropertyName}}' must be one of: {string.Join(", ", GetNearbyCommercialServicesQuery.AllowedCategories)}.");

        RuleFor(query => query.Page)
            .GreaterThanOrEqualTo(GetNearbyCommercialServicesQuery.MinPage);

        RuleFor(query => query.PageSize)
            .InclusiveBetween(GetNearbyCommercialServicesQuery.MinPageSize, GetNearbyCommercialServicesQuery.MaxPageSize);
    }
}
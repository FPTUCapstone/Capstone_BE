using FluentValidation;

using TripMate.Domain.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.PointsOfInterest.Contact;

public sealed class UpdatePoiContactCommandValidator : AbstractValidator<UpdatePoiContactCommand>
{
    public UpdatePoiContactCommandValidator()
    {
        RuleFor(command => command.PoiId).GreaterThan(0);
        RuleFor(command => command.ExpectedUpdatedAtUtc).NotNull();
        When(command => command.GoogleMaps != null, () =>
        {
            RuleFor(command => command.GoogleMaps!.Url).Must(PoiGoogleMaps.ValidLink)
                .WithMessage("Use an HTTPS Google Maps place link.");
            RuleFor(command => command.GoogleMaps!.PlaceId).Must(PoiGoogleMaps.ValidPlaceId)
                .WithMessage("Invalid Google Place ID.");
        });

        RuleFor(command => command.PhoneNumber)
            .Must(phone => Accepts(() => PointOfInterest.NormalizePhoneNumber(phone)))
            .WithMessage(
                $"'{{PropertyName}}' must hold 6 to 15 digits with only +, spaces, dots, dashes or parentheses, " +
                $"and be {PointOfInterest.PhoneNumberMaxLength} characters or fewer.");

        RuleFor(command => command.WebsiteUrl)
            .Must(website => Accepts(() => PointOfInterest.NormalizeWebsiteUrl(website)))
            .WithMessage(
                $"'{{PropertyName}}' must be an absolute HTTP(S) URL of {PointOfInterest.WebsiteUrlMaxLength} characters or fewer.");
    }

    private static bool Accepts(Func<string?> normalize)
    {
        try
        {
            normalize();
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
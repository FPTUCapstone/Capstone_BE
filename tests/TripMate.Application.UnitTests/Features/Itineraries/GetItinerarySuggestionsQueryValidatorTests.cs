using FluentAssertions;

using TripMate.Application.Features.Itineraries.Suggestions;

namespace TripMate.Application.UnitTests.Features.Itineraries;

public sealed class GetItinerarySuggestionsQueryValidatorTests
{
    private readonly GetItinerarySuggestionsQueryValidator validator = new();

    [Fact]
    public void IndoorOnly_WithReplace_IsValid()
    {
        var query = new GetItinerarySuggestionsQuery(1, 2, GetItinerarySuggestionsQuery.KindReplace, null, 3, IndoorOnly: true);

        validator.Validate(query).IsValid.Should().BeTrue();
    }

    [Fact]
    public void IndoorOnly_WithFood_IsRejected()
    {
        var query = new GetItinerarySuggestionsQuery(1, 2, GetItinerarySuggestionsQuery.KindFood, 3, null, IndoorOnly: true);

        var result = validator.Validate(query);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.PropertyName == nameof(GetItinerarySuggestionsQuery.IndoorOnly));
    }

    [Fact]
    public void Food_WithoutIndoorOnly_StaysValid()
    {
        var query = new GetItinerarySuggestionsQuery(1, 2, GetItinerarySuggestionsQuery.KindFood, 3, null);

        validator.Validate(query).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Fill_WithoutAnchorIds_IsValid()
    {
        var query = new GetItinerarySuggestionsQuery(1, 2, GetItinerarySuggestionsQuery.KindFill, null, null);

        validator.Validate(query).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Fill_WithIndoorOnly_IsRejected()
    {
        var query = new GetItinerarySuggestionsQuery(1, 2, GetItinerarySuggestionsQuery.KindFill, null, null, IndoorOnly: true);

        var result = validator.Validate(query);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(error => error.PropertyName == nameof(GetItinerarySuggestionsQuery.IndoorOnly));
    }
}
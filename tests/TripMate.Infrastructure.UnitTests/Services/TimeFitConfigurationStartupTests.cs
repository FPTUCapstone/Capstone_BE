using FluentAssertions;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using TripMate.Application.Features.Scheduling.TimeOfDay;
using TripMate.Domain.Constants;

namespace TripMate.Infrastructure.UnitTests.Services;

public class TimeFitConfigurationStartupTests
{
    private static TimeFitOptions BindAndValidate(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddOptions<TimeFitOptions>()
            .Bind(configuration.GetSection(TimeFitOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TimeFitOptions>, TimeFitOptionsValidator>();

        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<TimeFitOptions>>().Value;
    }

    [Fact]
    public void ShippedAppSettings_ContainsValidTimeFitSection_AndPassesValidation()
    {
        var appsettingsPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "../../../../../src/TripMate.Api/appsettings.json"));

        var configuration = new ConfigurationBuilder()
            .AddJsonFile(appsettingsPath, optional: false)
            .Build();

        var options = BindAndValidate(configuration);

        options.Should().NotBeNull();
        options.Version.Should().Be("2026.1");
        options.CoolMorningFactor.Should().Be(1.10);
        options.MiddayOutdoorFactor.Should().Be(0.70);
        options.MiddayMixedFactor.Should().Be(0.85);
        options.MiddayEnd.Should().Be(new TimeOnly(16, 0));
        options.SunsetFactor.Should().Be(1.20);
        options.NightNatureFactor.Should().Be(0.30);

        options.CategoryProfiles.Should().NotBeNull();
        options.CategoryProfiles!.Keys.Should().BeEquivalentTo(
            PoiCategoryNames.Beach,
            PoiCategoryNames.Nature,
            PoiCategoryNames.NaturalAttraction,
            PoiCategoryNames.Relaxation,
            PoiCategoryNames.Architecture);

        AssertProfile(
            options.CategoryProfiles[PoiCategoryNames.Beach],
            [(new TimeOnly(5, 0), new TimeOnly(8, 30), 1.15), (new TimeOnly(15, 30), new TimeOnly(18, 0), 1.15)],
            [(new TimeOnly(9, 0), new TimeOnly(15, 0), 0.30)]);

        AssertProfile(
            options.CategoryProfiles[PoiCategoryNames.Nature],
            [(new TimeOnly(6, 0), new TimeOnly(10, 0), 1.15), (new TimeOnly(15, 0), new TimeOnly(17, 30), 1.15)],
            [(new TimeOnly(11, 0), new TimeOnly(15, 0), 0.70)]);

        AssertProfile(
            options.CategoryProfiles[PoiCategoryNames.NaturalAttraction],
            [(new TimeOnly(6, 0), new TimeOnly(10, 0), 1.15), (new TimeOnly(15, 0), new TimeOnly(17, 30), 1.15)],
            [(new TimeOnly(11, 0), new TimeOnly(15, 0), 0.70)]);

        AssertProfile(
            options.CategoryProfiles[PoiCategoryNames.Relaxation],
            [(new TimeOnly(6, 0), new TimeOnly(9, 0), 1.15), (new TimeOnly(16, 0), new TimeOnly(21, 0), 1.15)],
            [(new TimeOnly(11, 0), new TimeOnly(15, 0), 0.70)]);

        AssertProfile(
            options.CategoryProfiles[PoiCategoryNames.Architecture],
            [(new TimeOnly(6, 0), new TimeOnly(9, 0), 1.15), (new TimeOnly(18, 0), new TimeOnly(22, 0), 1.15)],
            [(new TimeOnly(11, 0), new TimeOnly(15, 0), 0.70)]);

        // Code defaults must match shipped appsettings.json exactly.
        new TimeFitOptions().EffectiveCategoryProfiles.Should().BeEquivalentTo(options.CategoryProfiles);
    }

    [Fact]
    public void Missing_TimeFitSection_FailsStartupValidation()
    {
        var emptyConfig = new ConfigurationBuilder().Build();

        var act = () => BindAndValidate(emptyConfig);

        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*Version*");
    }

    [Theory]
    [InlineData("10:00:00", "09:00:00", "1.15")]
    [InlineData("09:00:00", "09:00:00", "1.15")]
    public void CategoryProfile_WithStartGreaterOrEqualEnd_FailsStartupValidation(string start, string end, string factor)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{TimeFitOptions.SectionName}:Version"] = "2026.1",
                [$"{TimeFitOptions.SectionName}:CategoryProfiles:Beach:GoodWindows:0:Start"] = start,
                [$"{TimeFitOptions.SectionName}:CategoryProfiles:Beach:GoodWindows:0:End"] = end,
                [$"{TimeFitOptions.SectionName}:CategoryProfiles:Beach:GoodWindows:0:Factor"] = factor,
            })
            .Build();

        var act = () => BindAndValidate(config);

        act.Should().Throw<OptionsValidationException>();
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0.3")]
    public void CategoryProfile_WithNonPositiveFactor_FailsStartupValidation(string factor)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{TimeFitOptions.SectionName}:Version"] = "2026.1",
                [$"{TimeFitOptions.SectionName}:CategoryProfiles:Beach:AvoidWindows:0:Start"] = "09:00:00",
                [$"{TimeFitOptions.SectionName}:CategoryProfiles:Beach:AvoidWindows:0:End"] = "15:00:00",
                [$"{TimeFitOptions.SectionName}:CategoryProfiles:Beach:AvoidWindows:0:Factor"] = factor,
            })
            .Build();

        var act = () => BindAndValidate(config);

        act.Should().Throw<OptionsValidationException>();
    }

    [Theory]
    [InlineData("25:00:00", "15:00:00")]
    [InlineData("not-a-time", "15:00:00")]
    [InlineData("09:00:00", "invalid")]
    public void CategoryProfile_WithInvalidTimeString_FailsStartupValidation(string start, string end)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{TimeFitOptions.SectionName}:Version"] = "2026.1",
                [$"{TimeFitOptions.SectionName}:CategoryProfiles:Beach:AvoidWindows:0:Start"] = start,
                [$"{TimeFitOptions.SectionName}:CategoryProfiles:Beach:AvoidWindows:0:End"] = end,
                [$"{TimeFitOptions.SectionName}:CategoryProfiles:Beach:AvoidWindows:0:Factor"] = "0.30",
            })
            .Build();

        var act = () => BindAndValidate(config);

        act.Should().Throw<OptionsValidationException>();
    }

    [Fact]
    public void CategoryProfile_WithMissingStartOrEnd_FailsStartupValidation()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{TimeFitOptions.SectionName}:Version"] = "2026.1",
                [$"{TimeFitOptions.SectionName}:CategoryProfiles:Beach:AvoidWindows:0:Start"] = "09:00:00",
                [$"{TimeFitOptions.SectionName}:CategoryProfiles:Beach:AvoidWindows:0:Factor"] = "0.30",
            })
            .Build();

        var act = () => BindAndValidate(config);

        act.Should().Throw<OptionsValidationException>();
    }

    private static void AssertProfile(
        CategoryTimeFitProfile profile,
        (TimeOnly Start, TimeOnly End, double Factor)[] expectedGood,
        (TimeOnly Start, TimeOnly End, double Factor)[] expectedAvoid)
    {
        profile.GoodWindows.Should().HaveCount(expectedGood.Length);
        for (var i = 0; i < expectedGood.Length; i++)
        {
            profile.GoodWindows[i].TryGetRange(out var start, out var end).Should().BeTrue();
            start.Should().Be(expectedGood[i].Start);
            end.Should().Be(expectedGood[i].End);
            profile.GoodWindows[i].Factor.Should().BeApproximately(expectedGood[i].Factor, 1e-6);
        }

        profile.AvoidWindows.Should().HaveCount(expectedAvoid.Length);
        for (var i = 0; i < expectedAvoid.Length; i++)
        {
            profile.AvoidWindows[i].TryGetRange(out var start, out var end).Should().BeTrue();
            start.Should().Be(expectedAvoid[i].Start);
            end.Should().Be(expectedAvoid[i].End);
            profile.AvoidWindows[i].Factor.Should().BeApproximately(expectedAvoid[i].Factor, 1e-6);
        }
    }
}
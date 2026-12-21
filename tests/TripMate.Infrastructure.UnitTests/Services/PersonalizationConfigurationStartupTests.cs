using FluentAssertions;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using TripMate.Application.Features.Scheduling.Personalization;

namespace TripMate.Infrastructure.UnitTests.Services;

public class PersonalizationConfigurationStartupTests
{
    [Fact]
    public void ShippedAppSettings_ContainsValidPersonalizationSection_AndPassesValidation()
    {
        var appsettingsPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "../../../../../src/TripMate.Api/appsettings.json"));

        var configuration = new ConfigurationBuilder()
            .AddJsonFile(appsettingsPath, optional: false)
            .Build();

        var services = new ServiceCollection();
        services.AddOptions<PersonalizationOptions>()
            .Bind(configuration.GetSection(PersonalizationOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PersonalizationOptions>, PersonalizationOptionsValidator>();

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<PersonalizationOptions>>().Value;

        options.Should().NotBeNull();
        options.Pace.Should().HaveCount(3);
        options.GammaDefault.Should().Be(0.6);
        options.GammaLoved.Should().Be(0.75);
        options.RhoEffortPerHour.Should().Be(0.05);
        options.TagToCategory["heritage"].Should().Contain(["Heritage", "History", "Culture"]);
        options.TagToCategory["architecture"].Should().Contain(["Architecture", "Heritage", "History"]);
        options.TagToCategory["shopping"].Should().Contain("Shopping");
        options.TagToCategory["relaxation"].Should().Contain(["Beach", "Relaxation"]);
        // Loving nature must not pull city parks (Relaxation) into the plan.
        options.TagToCategory["nature"].Should().BeEquivalentTo(["Nature", "Natural attraction"]);
    }

    [Theory]
    [InlineData("Architecture")]
    [InlineData("Adventure")]
    [InlineData("History")]
    [InlineData("Shopping")]
    [InlineData("Heritage")]
    [InlineData("Beach")]
    [InlineData("Relaxation")]
    [InlineData("Culture & Museum")]
    public void ShippedAppSettings_CapsRepeatableGroupsAtOneEvenWhenLoved(string group)
    {
        var appsettingsPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "../../../../../src/TripMate.Api/appsettings.json"));
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(appsettingsPath, optional: false)
            .Build();

        var services = new ServiceCollection();
        services.AddOptions<TripMate.Application.Features.Scheduling.Common.SchedulingGenerationOptions>()
            .Bind(configuration.GetSection(TripMate.Application.Features.Scheduling.Common.SchedulingGenerationOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<TripMate.Application.Features.Scheduling.Common.SchedulingGenerationOptions>,
            TripMate.Application.Features.Scheduling.Common.SchedulingGenerationOptionsValidator>();

        using var provider = services.BuildServiceProvider();
        var caps = provider.GetRequiredService<IOptions<TripMate.Application.Features.Scheduling.Common.SchedulingGenerationOptions>>()
            .Value.DiversityCaps;

        configuration[$"SchedulingGeneration:DiversityCaps:GroupOverrides:{group}:Loved"].Should().Be("1");
        configuration[$"SchedulingGeneration:DiversityCaps:GroupOverrides:{group}:Other"].Should().Be("1");
        caps.GetBaseCap(group, isLoved: true).Should().Be(1);
        caps.GetBaseCap(group, isLoved: false).Should().Be(1);
    }

    [Fact]
    public void Missing_PersonalizationSection_FailsStartupValidation()
    {
        var emptyConfig = new ConfigurationBuilder().Build();

        var services = new ServiceCollection();
        services.AddOptions<PersonalizationOptions>()
            .Bind(emptyConfig.GetSection(PersonalizationOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PersonalizationOptions>, PersonalizationOptionsValidator>();

        using var provider = services.BuildServiceProvider();
        var act = () => provider.GetRequiredService<IOptions<PersonalizationOptions>>().Value;

        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*Pace*");
    }

    [Fact]
    public void ShippedAppSettings_BindsDiversityCaps_AndRejectsLimitBelowOneAtStartup()
    {
        var appsettingsPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "../../../../../src/TripMate.Api/appsettings.json"));

        var validConfig = new ConfigurationBuilder()
            .AddJsonFile(appsettingsPath, optional: false)
            .Build();
        validConfig["SchedulingGeneration:DiversityCaps:DefaultLoved"].Should().Be("2");
        validConfig["SchedulingGeneration:DiversityCaps:DefaultOther"].Should().Be("1");
        validConfig["SchedulingGeneration:DiversityCaps:GroupOverrides:Heritage:Loved"].Should().Be("1");
        validConfig["SchedulingGeneration:DiversityCaps:GroupOverrides:Beach:Loved"].Should().Be("1");
        validConfig["SchedulingGeneration:DiversityCaps:GroupOverrides:Relaxation:Loved"].Should().Be("1");
        validConfig["SchedulingGeneration:DiversityCaps:GroupOverrides:Culture & Museum:Loved"].Should().Be("1");
        validConfig["SchedulingGeneration:DiversityCaps:GroupOverrides:Culture & Museum:Other"].Should().Be("1");
        validConfig["SchedulingGeneration:Csp:WeightedMaxNodes"].Should().Be("300000");

        var invalidConfig = new ConfigurationBuilder()
            .AddJsonFile(appsettingsPath, optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SchedulingGeneration:DiversityCaps:GroupOverrides:Heritage:Loved"] = "0",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddOptions<TripMate.Application.Features.Scheduling.Common.SchedulingGenerationOptions>()
            .Bind(invalidConfig.GetSection(TripMate.Application.Features.Scheduling.Common.SchedulingGenerationOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<
            IValidateOptions<TripMate.Application.Features.Scheduling.Common.SchedulingGenerationOptions>,
            TripMate.Application.Features.Scheduling.Common.SchedulingGenerationOptionsValidator>();

        using var provider = services.BuildServiceProvider();
        var act = () => provider.GetRequiredService<IOptions<TripMate.Application.Features.Scheduling.Common.SchedulingGenerationOptions>>().Value;

        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*DiversityCaps*");
    }
}
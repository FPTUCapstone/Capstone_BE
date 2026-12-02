using FluentAssertions;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

using TripMate.Api.Common;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Navigation.Common;

namespace TripMate.Api.IntegrationTests.Navigation;

/// <summary>
/// Locks the HTTP status of navigation failures that describe the session state rather than the request
/// (audit 2026-12-02 bug #5: an interrupted session fell through to the 400 default).
/// </summary>
public sealed class NavigationFailureStatusMappingTests
{
    [Theory]
    [InlineData(NavigationErrorCodes.SessionInterrupted)]
    [InlineData(NavigationErrorCodes.SessionCompleted)]
    public void HandleFailure_SessionStateConflict_Returns409(string errorCode)
    {
        var controller = new ProbeController
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    RequestServices = new ServiceCollection().AddLogging().AddControllers().Services
                        .BuildServiceProvider(),
                },
            },
        };

        var response = controller.Map(Result.Failure(errorCode, "The navigation session cannot continue."));

        response.Should().BeOfType<ObjectResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status409Conflict);
    }

    private sealed class ProbeController() : ApiControllerBase(null!)
    {
        public ActionResult Map(Result result) => HandleFailure(result);
    }
}
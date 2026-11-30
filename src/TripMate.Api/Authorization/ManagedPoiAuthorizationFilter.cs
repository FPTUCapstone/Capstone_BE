using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

using TripMate.Application.Features.PointsOfInterest.Management;
using TripMate.Domain.Enums;

namespace TripMate.Api.Authorization;

// MVC authorization deliberately runs here so no-store also covers challenges,
// forbidden responses and automatic model-binding errors before the action runs.
// The built-in filter uses the existing authentication scheme and policy evaluator.
internal sealed class ManagedPoiAuthorizationFilter : AuthorizeFilter
{
    public ManagedPoiAuthorizationFilter()
        : base(new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireRole(nameof(UserRole.Administrator), nameof(UserRole.Staff))
            .Build())
    {
    }

    public override async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        await base.OnAuthorizationAsync(context);
        if (context.Result is ForbidResult)
        {
            var problem = context.HttpContext.RequestServices
                .GetRequiredService<ProblemDetailsFactory>()
                .CreateProblemDetails(context.HttpContext, StatusCodes.Status403Forbidden,
                    "You do not have permission to access this resource.");
            problem.Extensions["errorCode"] = ManagedPoiErrors.AccessRequired;
            context.Result = new ObjectResult(problem)
            {
                StatusCode = StatusCodes.Status403Forbidden,
                ContentTypes = { "application/problem+json" },
            };
        }
    }
}
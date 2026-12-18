using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Common;
using TripMate.Application.Features.Admin.ServiceRefunds;
using TripMate.Application.Features.ServiceProviderRequests;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

/// <summary>TM-231 spec §7 / §12.4 D5: Staff list of service-booking refunds still owed by providers (read only).</summary>
[Authorize(Roles = nameof(UserRole.Staff))]
[Route("api/v1/admin/service-bookings/refunds")]
public sealed class AdminServiceRefundsController(ISender sender) : ApiControllerBase(sender)
{
    [HttpGet]
    public async Task<IActionResult> ListPending([FromQuery] int? olderThanDays, [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = ListPendingServiceRefunds.DefaultPageSize, CancellationToken token = default)
    {
        var result = await Sender.Send(new ListPendingServiceRefunds(olderThanDays, pageNumber, pageSize), token);
        if (result.IsSuccess) return Ok(result.Value);
        var status = result.ErrorCode == ProviderRequestErrors.Forbidden
            ? StatusCodes.Status403Forbidden : StatusCodes.Status400BadRequest;
        return Problem(title: result.ErrorMessage, statusCode: status,
            extensions: new Dictionary<string, object?> { ["errorCode"] = result.ErrorCode });
    }
}
using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using TripMate.Api.Common;
using TripMate.Application.Features.Operator.PaymentChannels.GetChannel;
using TripMate.Application.Features.Operator.PaymentChannels.Submit;
using TripMate.Application.Features.Operator.PaymentChannels.Verify;
using TripMate.Domain.Enums;

namespace TripMate.Api.Controllers.V1;

/// <summary>
/// TM-231 plan C2 (spec P2): a Service Provider connects its own payOS channel, which receives the online payments of
/// its services. Same handlers and Staff approval as <see cref="OperatorPaymentChannelController"/>.
/// </summary>
[Authorize(Roles = nameof(UserRole.ServiceProvider))]
[Route("api/v1/provider/payment-channel")]
public sealed class ProviderPaymentChannelController(ISender sender) : ApiControllerBase(sender)
{
    [HttpGet]
    public async Task<IActionResult> GetChannel(CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new GetOperatorPaymentChannelQuery(), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPut]
    public async Task<IActionResult> SubmitCredentials(
        [FromBody] OperatorPaymentChannelController.SubmitCredentialsRequest request,
        CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new SubmitPaymentChannelCredentialsCommand(
            request.ClientId,
            request.ApiKey,
            request.ChecksumKey,
            request.BeneficiaryAccountNumber,
            request.BeneficiaryAccountName,
            request.BeneficiaryBankCode),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }

    [HttpPost("verify")]
    public async Task<IActionResult> Verify(CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new VerifyPaymentChannelCommand(), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : HandleFailure(result);
    }
}
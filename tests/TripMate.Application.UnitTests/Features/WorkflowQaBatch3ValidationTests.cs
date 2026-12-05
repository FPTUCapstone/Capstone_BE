using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Features.Authentication.PasswordReset;
using TripMate.Application.Features.Authentication.Register;
using TripMate.Application.Features.Traveler.Payments.Cancel;
using TripMate.Application.Features.Traveler.Payments.Common;
using TripMate.Application.UnitTests.TestUtilities;
using TripMate.Domain.Enums;

namespace TripMate.Application.UnitTests.Features;

public sealed class WorkflowQaBatch3ValidationTests
{
    [Fact]
    public void RegisterTravelerValidator_AcceptsPhoneWithSurroundingWhitespace()
    {
        var validator = new RegisterTravelerCommandValidator();
        var command = new RegisterTravelerCommand(
            Email: "traveler@tripmate.vn",
            Password: "Password1!",
            FullName: "Nguyen Van A",
            PhoneNumber: " 0901234567 ",
            AcceptedTerms: true,
            FirebaseIdToken: "token");

        var result = validator.Validate(command);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void ConfirmPasswordResetValidator_AcceptsTrimmedSixDigitCodeAndRejectsNonDigits()
    {
        var validator = new ConfirmPasswordResetCommandValidator();

        validator.Validate(new ConfirmPasswordResetCommand("user@tripmate.vn", " 123456 ", "NewPass1!"))
            .IsValid.Should().BeTrue();
        validator.Validate(new ConfirmPasswordResetCommand("user@tripmate.vn", "12345a", "NewPass1!"))
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task CancelPaymentLinkHandler_NonPositiveBookingId_ReturnsNotFound()
    {
        await using var db = TestDbContext.Create();
        var handler = new CancelPaymentLinkCommandHandler(
            db,
            new FakeCurrentUserService { UserId = 10, Role = nameof(UserRole.Traveler) },
            new UnusedCompletionProcessor(),
            new UnusedPaymentGateway(),
            new FakeOperatorPaymentGatewayFactory(),
            new FakePaymentCredentialProtector(),
            new PaymentOptions(),
            NullLogger<CancelPaymentLinkCommandHandler>.Instance);

        var result = await handler.Handle(new CancelPaymentLinkCommand(0), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(PaymentErrorCodes.PaymentNotFound);
    }

    private sealed class UnusedCompletionProcessor : IPaymentCompletionProcessor
    {
        public Task<TripMate.Application.Common.Models.Result<PaymentCompletionResult>> CompleteAsync(
            long? transactionId, long? orderCode, PaymentTransactionStatus outcome,
            string? gatewayRef, string? rawResponse, decimal? verifiedAmount, string? verifiedCurrency,
            CancellationToken cancellationToken = default, DateTimeOffset? verifiedPaidAtUtc = null) =>
            throw new NotImplementedException();
    }

    private sealed class UnusedPaymentGateway : IPaymentGateway
    {
        public PaymentGateway Gateway => PaymentGateway.Mock;

        public Task<PaymentLinkResult> CreatePaymentLinkAsync(PaymentLinkRequest request, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task CancelPaymentLinkAsync(PaymentLinkCancellationRequest request, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
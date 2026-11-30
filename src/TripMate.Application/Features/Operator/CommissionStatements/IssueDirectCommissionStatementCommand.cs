using MediatR;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;

namespace TripMate.Application.Features.Operator.CommissionStatements;

public sealed record IssueDirectCommissionStatementCommand(long TourOperatorUserId, string Period)
    : IRequest<Result<IssueDirectCommissionStatementResponse>>;
public sealed record IssueDirectCommissionStatementResponse(long StatementId, long CommissionAmountVnd);

public sealed class IssueDirectCommissionStatementCommandHandler(IApplicationDbContext db, ICurrentUserService user, IDateTimeProvider clock)
    : IRequestHandler<IssueDirectCommissionStatementCommand, Result<IssueDirectCommissionStatementResponse>>
{
    public Task<Result<IssueDirectCommissionStatementResponse>> Handle(IssueDirectCommissionStatementCommand request, CancellationToken ct)
    {
        if (!DirectCommissionAccess.Allowed(user, true))
            return Task.FromResult(Result.Failure<IssueDirectCommissionStatementResponse>("commission.forbidden", "Administration access required."));
        return DirectCommissionStatementIssuer.IssueAsync(db, clock, user.UserId, request.TourOperatorUserId, request.Period, ct);
    }
}

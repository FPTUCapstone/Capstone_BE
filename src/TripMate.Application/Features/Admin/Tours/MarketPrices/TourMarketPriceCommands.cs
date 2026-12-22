using System.Globalization;
using System.Text.Json;

using FluentValidation;

using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Tours.MarketPrices;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Admin.Tours.MarketPrices;

public sealed record CreateTourMarketPriceReferenceCommand(
    long TourId,
    string SourceName,
    string ExternalTourTitle,
    string ExternalUrl,
    long PriceVnd,
    int DurationDays,
    string? InclusionsSummary,
    string? Notes,
    DateTimeOffset? ObservedAtUtc,
    bool IsActive = true) : IRequest<Result<AdminTourMarketPriceReferenceDto>>;

public sealed record UpdateTourMarketPriceReferenceCommand(
    long TourId,
    long ReferenceId,
    string SourceName,
    string ExternalTourTitle,
    string ExternalUrl,
    long PriceVnd,
    int DurationDays,
    string? InclusionsSummary,
    string? Notes,
    DateTimeOffset? ObservedAtUtc,
    bool IsActive) : IRequest<Result<AdminTourMarketPriceReferenceDto>>;

public sealed record DeleteTourMarketPriceReferenceCommand(
    long TourId,
    long ReferenceId) : IRequest<Result>;

public sealed class CreateTourMarketPriceReferenceCommandValidator
    : AbstractValidator<CreateTourMarketPriceReferenceCommand>
{
    public CreateTourMarketPriceReferenceCommandValidator()
    {
        RuleFor(command => command.TourId).GreaterThan(0);
        RuleFor(command => command.SourceName)
            .NotEmpty()
            .Must(value => !string.IsNullOrWhiteSpace(value))
            .WithMessage("Tên nền tảng / đơn vị bán tour không được để trống.")
            .MaximumLength(TourMarketPriceReference.SourceNameMaxLength);
        RuleFor(command => command.ExternalTourTitle)
            .NotEmpty()
            .Must(value => !string.IsNullOrWhiteSpace(value))
            .WithMessage("Tên tour đối chiếu không được để trống.")
            .MaximumLength(TourMarketPriceReference.ExternalTourTitleMaxLength);
        RuleFor(command => command.ExternalUrl)
            .NotEmpty()
            .Must(TourMarketPriceReference.IsValidExternalUrl)
            .WithMessage("Đường dẫn nguồn phải bắt đầu bằng http:// hoặc https:// và hợp lệ.");
        RuleFor(command => command.PriceVnd)
            .GreaterThan(0)
            .WithMessage("Giá tham chiếu phải lớn hơn 0 VND.");
        RuleFor(command => command.DurationDays)
            .InclusiveBetween(TourMarketPriceReference.MinDurationDays, TourMarketPriceReference.MaxDurationDays);
        RuleFor(command => command.InclusionsSummary)
            .MaximumLength(TourMarketPriceReference.InclusionsSummaryMaxLength)
            .When(command => !string.IsNullOrWhiteSpace(command.InclusionsSummary));
        RuleFor(command => command.Notes)
            .MaximumLength(TourMarketPriceReference.NotesMaxLength)
            .When(command => !string.IsNullOrWhiteSpace(command.Notes));
    }
}

public sealed class UpdateTourMarketPriceReferenceCommandValidator
    : AbstractValidator<UpdateTourMarketPriceReferenceCommand>
{
    public UpdateTourMarketPriceReferenceCommandValidator()
    {
        RuleFor(command => command.TourId).GreaterThan(0);
        RuleFor(command => command.ReferenceId).GreaterThan(0);
        RuleFor(command => command.SourceName)
            .NotEmpty()
            .Must(value => !string.IsNullOrWhiteSpace(value))
            .WithMessage("Tên nền tảng / đơn vị bán tour không được để trống.")
            .MaximumLength(TourMarketPriceReference.SourceNameMaxLength);
        RuleFor(command => command.ExternalTourTitle)
            .NotEmpty()
            .Must(value => !string.IsNullOrWhiteSpace(value))
            .WithMessage("Tên tour đối chiếu không được để trống.")
            .MaximumLength(TourMarketPriceReference.ExternalTourTitleMaxLength);
        RuleFor(command => command.ExternalUrl)
            .NotEmpty()
            .Must(TourMarketPriceReference.IsValidExternalUrl)
            .WithMessage("Đường dẫn nguồn phải bắt đầu bằng http:// hoặc https:// và hợp lệ.");
        RuleFor(command => command.PriceVnd)
            .GreaterThan(0)
            .WithMessage("Giá tham chiếu phải lớn hơn 0 VND.");
        RuleFor(command => command.DurationDays)
            .InclusiveBetween(TourMarketPriceReference.MinDurationDays, TourMarketPriceReference.MaxDurationDays);
        RuleFor(command => command.InclusionsSummary)
            .MaximumLength(TourMarketPriceReference.InclusionsSummaryMaxLength)
            .When(command => !string.IsNullOrWhiteSpace(command.InclusionsSummary));
        RuleFor(command => command.Notes)
            .MaximumLength(TourMarketPriceReference.NotesMaxLength)
            .When(command => !string.IsNullOrWhiteSpace(command.Notes));
    }
}

public sealed class CreateTourMarketPriceReferenceCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider)
    : IRequestHandler<CreateTourMarketPriceReferenceCommand, Result<AdminTourMarketPriceReferenceDto>>
{
    public async Task<Result<AdminTourMarketPriceReferenceDto>> Handle(
        CreateTourMarketPriceReferenceCommand request,
        CancellationToken cancellationToken)
    {
        if (!AdminTourMarketPriceAccess.IsAllowed(currentUserService))
        {
            return Result.Failure<AdminTourMarketPriceReferenceDto>(
                TourMarketPriceErrorCodes.AccessRequired,
                "Staff or Administrator access is required.");
        }

        DateTimeOffset now = dateTimeProvider.UtcNow.ToUniversalTime();
        DateTimeOffset observedAtUtc = (request.ObservedAtUtc ?? now).ToUniversalTime();
        if (observedAtUtc > now.AddDays(1))
        {
            return Result.Failure<AdminTourMarketPriceReferenceDto>(
                TourMarketPriceErrorCodes.InvalidRequest,
                "Thời điểm ghi nhận giá không được ở tương lai.");
        }

        Tour? tour = await dbContext.Tours
            .SingleOrDefaultAsync(candidate => candidate.Id == request.TourId, cancellationToken);
        if (tour is null)
        {
            return Result.Failure<AdminTourMarketPriceReferenceDto>(
                TourMarketPriceErrorCodes.TourNotFound,
                "Tour not found.");
        }

        int existingCount = await dbContext.TourMarketPriceReferences
            .AsNoTracking()
            .CountAsync(reference => reference.TourId == tour.Id, cancellationToken);
        if (existingCount >= TourMarketPriceReference.MaxReferencesPerTour)
        {
            return Result.Failure<AdminTourMarketPriceReferenceDto>(
                TourMarketPriceErrorCodes.LimitReached,
                $"Mỗi tour chỉ hỗ trợ tối đa {TourMarketPriceReference.MaxReferencesPerTour} nguồn giá đối chiếu.");
        }

        TourMarketPriceReference entity = TourMarketPriceReference.Create(
            tour,
            request.SourceName,
            request.ExternalTourTitle,
            request.ExternalUrl,
            request.PriceVnd,
            request.DurationDays,
            observedAtUtc,
            currentUserService.UserId,
            now,
            request.InclusionsSummary,
            request.Notes,
            request.IsActive);

        dbContext.TourMarketPriceReferences.Add(entity);
        await dbContext.SaveChangesAsync(cancellationToken);

        dbContext.AuditLogs.Add(new AuditLog(
            currentUserService.UserId,
            TourMarketPriceReference.AuditActionCreate,
            TourMarketPriceReference.AuditEntityName,
            entity.Id,
            now,
            afterData: SerializeAuditSnapshot(entity)));
        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(MapAdminDto(entity, tour.BasePrice));
    }

    internal static AdminTourMarketPriceReferenceDto MapAdminDto(
        TourMarketPriceReference entity,
        decimal tourBasePrice)
    {
        long basePrice = TourMarketPriceCalculator.ToWholeVnd(tourBasePrice);
        long externalPrice = TourMarketPriceCalculator.ToWholeVnd(entity.PriceVnd);
        long perDay = TourMarketPriceCalculator.PricePerDay(externalPrice, entity.DurationDays);
        long diffVnd = externalPrice - basePrice;
        decimal? diffPercent = TourMarketPriceCalculator.ComputeDiffPercent(basePrice, externalPrice);

        return new AdminTourMarketPriceReferenceDto(
            entity.Id.ToString(CultureInfo.InvariantCulture),
            entity.TourId.ToString(CultureInfo.InvariantCulture),
            entity.SourceName,
            entity.ExternalTourTitle,
            entity.ExternalUrl,
            externalPrice,
            TourMarketPriceCalculator.Currency,
            entity.DurationDays,
            perDay,
            diffVnd,
            diffPercent,
            entity.InclusionsSummary,
            entity.Notes,
            entity.ObservedAtUtc.UtcDateTime,
            entity.IsActive,
            entity.CreatedAtUtc.UtcDateTime,
            entity.UpdatedAtUtc.UtcDateTime);
    }

    internal static string SerializeAuditSnapshot(TourMarketPriceReference entity) =>
        JsonSerializer.Serialize(new
        {
            tourId = entity.TourId,
            sourceName = entity.SourceName,
            externalTourTitle = entity.ExternalTourTitle,
            externalUrl = entity.ExternalUrl,
            priceVnd = TourMarketPriceCalculator.ToWholeVnd(entity.PriceVnd),
            durationDays = entity.DurationDays,
            inclusionsSummary = entity.InclusionsSummary,
            notes = entity.Notes,
            observedAtUtc = entity.ObservedAtUtc.UtcDateTime,
            isActive = entity.IsActive,
        });
}

public sealed class UpdateTourMarketPriceReferenceCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider)
    : IRequestHandler<UpdateTourMarketPriceReferenceCommand, Result<AdminTourMarketPriceReferenceDto>>
{
    public async Task<Result<AdminTourMarketPriceReferenceDto>> Handle(
        UpdateTourMarketPriceReferenceCommand request,
        CancellationToken cancellationToken)
    {
        if (!AdminTourMarketPriceAccess.IsAllowed(currentUserService))
        {
            return Result.Failure<AdminTourMarketPriceReferenceDto>(
                TourMarketPriceErrorCodes.AccessRequired,
                "Staff or Administrator access is required.");
        }

        DateTimeOffset now = dateTimeProvider.UtcNow.ToUniversalTime();
        DateTimeOffset observedAtUtc = (request.ObservedAtUtc ?? now).ToUniversalTime();
        if (observedAtUtc > now.AddDays(1))
        {
            return Result.Failure<AdminTourMarketPriceReferenceDto>(
                TourMarketPriceErrorCodes.InvalidRequest,
                "Thời điểm ghi nhận giá không được ở tương lai.");
        }

        TourMarketPriceReference? entity = await dbContext.TourMarketPriceReferences
            .Include(reference => reference.Tour)
            .SingleOrDefaultAsync(
                reference => reference.Id == request.ReferenceId && reference.TourId == request.TourId,
                cancellationToken);

        if (entity is null)
        {
            return Result.Failure<AdminTourMarketPriceReferenceDto>(
                TourMarketPriceErrorCodes.ReferenceNotFound,
                "Market price reference not found.");
        }

        string beforeSnapshot = CreateTourMarketPriceReferenceCommandHandler.SerializeAuditSnapshot(entity);

        entity.Update(
            request.SourceName,
            request.ExternalTourTitle,
            request.ExternalUrl,
            request.PriceVnd,
            request.DurationDays,
            observedAtUtc,
            request.IsActive,
            currentUserService.UserId,
            now,
            request.InclusionsSummary,
            request.Notes);

        dbContext.AuditLogs.Add(new AuditLog(
            currentUserService.UserId,
            TourMarketPriceReference.AuditActionUpdate,
            TourMarketPriceReference.AuditEntityName,
            entity.Id,
            now,
            beforeData: beforeSnapshot,
            afterData: CreateTourMarketPriceReferenceCommandHandler.SerializeAuditSnapshot(entity)));

        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(CreateTourMarketPriceReferenceCommandHandler.MapAdminDto(entity, entity.Tour.BasePrice));
    }
}

public sealed class DeleteTourMarketPriceReferenceCommandHandler(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider)
    : IRequestHandler<DeleteTourMarketPriceReferenceCommand, Result>
{
    public async Task<Result> Handle(
        DeleteTourMarketPriceReferenceCommand request,
        CancellationToken cancellationToken)
    {
        if (!AdminTourMarketPriceAccess.IsAllowed(currentUserService))
        {
            return Result.Failure(
                TourMarketPriceErrorCodes.AccessRequired,
                "Staff or Administrator access is required.");
        }

        if (request.TourId <= 0 || request.ReferenceId <= 0)
        {
            return Result.Failure(
                TourMarketPriceErrorCodes.ReferenceNotFound,
                "Market price reference not found.");
        }

        TourMarketPriceReference? entity = await dbContext.TourMarketPriceReferences
            .SingleOrDefaultAsync(
                reference => reference.Id == request.ReferenceId && reference.TourId == request.TourId,
                cancellationToken);

        if (entity is null)
        {
            return Result.Failure(
                TourMarketPriceErrorCodes.ReferenceNotFound,
                "Market price reference not found.");
        }

        DateTimeOffset now = dateTimeProvider.UtcNow.ToUniversalTime();
        string beforeSnapshot = CreateTourMarketPriceReferenceCommandHandler.SerializeAuditSnapshot(entity);
        long entityId = entity.Id;

        dbContext.TourMarketPriceReferences.Remove(entity);
        dbContext.AuditLogs.Add(new AuditLog(
            currentUserService.UserId,
            TourMarketPriceReference.AuditActionDelete,
            TourMarketPriceReference.AuditEntityName,
            entityId,
            now,
            beforeData: beforeSnapshot));

        await dbContext.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
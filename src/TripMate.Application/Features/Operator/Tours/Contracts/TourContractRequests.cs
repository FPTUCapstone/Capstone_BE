using MediatR;

using Microsoft.EntityFrameworkCore;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Admin.ContractTemplates.Common;
using TripMate.Application.Features.Operator.Tours.Common;
using TripMate.Domain.Entities;

namespace TripMate.Application.Features.Operator.Tours.Contracts;

public sealed record UploadTourContractCommand(byte[] Bytes, string FileName) : IRequest<Result<long>>;
public sealed record ActivateTourContractCommand(long VersionId) : IRequest<Result<long>>;
public sealed record DeleteTourContractCommand(long VersionId) : IRequest<Result>;
public sealed record GetTourContractPdfQuery(long? VersionId = null) : IRequest<Result<byte[]>>;
public sealed record ListTourContractsQuery() : IRequest<Result<IReadOnlyList<TourContractVersionItem>>>;
public sealed record TourContractVersionItem(string VersionId, string FileName, DateTimeOffset PublishedAt, bool IsCurrent);

public sealed class TourContractRequests(
    IApplicationDbContext dbContext,
    ICurrentUserService currentUser,
    IContractTemplateArtifactStorage storage)
    : IRequestHandler<UploadTourContractCommand, Result<long>>,
      IRequestHandler<ActivateTourContractCommand, Result<long>>,
      IRequestHandler<DeleteTourContractCommand, Result>,
      IRequestHandler<GetTourContractPdfQuery, Result<byte[]>>,
      IRequestHandler<ListTourContractsQuery, Result<IReadOnlyList<TourContractVersionItem>>>
{
    public const int MaxPdfBytes = 5 * 1024 * 1024;
    public const string FileName = "tour-contract.pdf";

    public async Task<Result<long>> Handle(UploadTourContractCommand request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long operatorId)
            return Result.Failure<long>(OperatorTourErrorCodes.TourNotFound, "Tour not found.");

        if (request.Bytes.Length > MaxPdfBytes || !request.Bytes.AsSpan().StartsWith("%PDF-"u8)
            || request.Bytes.AsSpan().LastIndexOf("%%EOF"u8) < 0)
            return Result.Failure<long>(ContractTemplateDocumentErrors.InvalidDocument, "Upload a PDF up to 5 MB.");

        var stored = await storage.StoreAsync(request.Bytes, cancellationToken);
        if (!stored.IsSuccess)
            return Result.Failure<long>(ContractTemplateDocumentErrors.StorageUnavailable, "PDF storage is unavailable.");

        var version = TourContractVersion.Create(
            operatorId, operatorId, NormalizeFileName(request.FileName), stored.Value.StorageKey, stored.Value.Sha256, DateTimeOffset.UtcNow);
        dbContext.TourContractVersions.Add(version);
        await dbContext.SaveChangesAsync(cancellationToken);
        return Result.Success(version.Id);
    }

    public async Task<Result<IReadOnlyList<TourContractVersionItem>>> Handle(
        ListTourContractsQuery request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long operatorId)
            return Result.Failure<IReadOnlyList<TourContractVersionItem>>(
                OperatorTourErrorCodes.TourNotFound, "Operator not found.");

        var versions = await dbContext.TourContractVersions.AsNoTracking()
            .Where(version => version.OperatorUserId == operatorId)
            .OrderByDescending(version => version.Id)
            .Select(version => new { version.Id, version.FileName, version.UploadedAt })
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<TourContractVersionItem>>(versions.Select((version, index) =>
            new TourContractVersionItem(version.Id.ToString(), version.FileName, version.UploadedAt, index == 0)).ToArray());
    }

    private static string NormalizeFileName(string value)
    {
        var name = Path.GetFileName(value.Replace('\\', '/')).Trim();
        return name.Length is > 0 and <= 255 && name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            && !name.Any(char.IsControl) ? name : FileName;
    }

    public async Task<Result<long>> Handle(ActivateTourContractCommand request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long operatorId)
            return Result.Failure<long>(OperatorTourErrorCodes.TourNotFound, "Operator not found.");

        var existing = await dbContext.TourContractVersions
            .Where(v => v.Id == request.VersionId && v.OperatorUserId == operatorId)
            .Select(v => new { v.FileName, v.StorageKey, v.Sha256 })
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is null)
            return Result.Failure<long>(ContractTemplateDocumentErrors.DocumentNotFound, "Contract version not found.");

        var clone = TourContractVersion.Create(
            operatorId, operatorId, existing.FileName, existing.StorageKey, existing.Sha256, DateTimeOffset.UtcNow);
        dbContext.TourContractVersions.Add(clone);
        await dbContext.SaveChangesAsync(cancellationToken);
        return Result.Success(clone.Id);
    }

    public async Task<Result> Handle(DeleteTourContractCommand request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long operatorId)
            return Result.Failure(OperatorTourErrorCodes.TourNotFound, "Operator not found.");

        var latestId = await dbContext.TourContractVersions
            .Where(v => v.OperatorUserId == operatorId)
            .OrderByDescending(v => v.Id)
            .Select(v => v.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (request.VersionId == latestId)
            return Result.Failure("CANNOT_DELETE_CURRENT", "Không thể xóa hợp đồng đang áp dụng.");

        var version = await dbContext.TourContractVersions
            .FirstOrDefaultAsync(v => v.Id == request.VersionId && v.OperatorUserId == operatorId, cancellationToken);
        if (version is null)
            return Result.Failure(ContractTemplateDocumentErrors.DocumentNotFound, "Contract version not found.");

        dbContext.TourContractVersions.Remove(version);
        await dbContext.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<byte[]>> Handle(GetTourContractPdfQuery request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not long operatorId)
            return Result.Failure<byte[]>(OperatorTourErrorCodes.TourNotFound, "Tour not found.");

        var key = await dbContext.TourContractVersions
            .Where(version => version.OperatorUserId == operatorId
                && (request.VersionId == null || version.Id == request.VersionId))
            .OrderByDescending(version => version.Id)
            .Select(version => version.StorageKey)
            .FirstOrDefaultAsync(cancellationToken);
        return key is null
            ? Result.Failure<byte[]>(ContractTemplateDocumentErrors.DocumentNotFound, "Tour contract not found.")
            : await storage.ReadAsync(key, cancellationToken);
    }

}
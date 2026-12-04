using System.Security.Claims;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using Microsoft.AspNetCore.Http;

namespace GlassDesk.Web.Services.Interfaces;

public record UploadEvidenceInput(
    string ComplaintId,
    EvidenceType EvidenceType,
    bool IsInternal,
    string? Caption,
    IReadOnlyList<IFormFile> Files
);

public record EvidenceDownloadResult(
    bool Success,
    int StatusCode,
    string? ErrorMessage,
    Stream? FileStream,
    string? ContentType,
    string? DownloadFileName
);

public record ResolutionEvidenceValidationResult(
    bool HasValidResolutionEvidence,
    int ResolutionEvidenceCount,
    string? ErrorMessage
);

public interface IProtectedEvidenceStorage
{
    string ResolvedRootPath { get; }

    Task<(string StoredFileName, string RelativeStoragePath, string Sha256Hash)> SaveFileAsync(
        string complaintId,
        Stream contentStream,
        string normalizedExtension,
        CancellationToken cancellationToken = default);

    Stream? OpenRead(string relativeStoragePath);
    bool FileExists(string relativeStoragePath);
    void DeleteIfExists(string relativeStoragePath);
}

public interface IEvidenceService
{
    WorkflowResult<bool> ValidateUploadBatch(IReadOnlyList<IFormFile>? files);

    Task<WorkflowResult<List<EvidenceAttachment>>> UploadEvidenceAsync(
        UploadEvidenceInput input,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default);

    Task<WorkflowResult<List<EvidenceAttachment>>> GetVisibleEvidenceForComplaintAsync(
        string complaintId,
        ClaimsPrincipal user);

    Task<EvidenceDownloadResult> GetAuthorizedDownloadAsync(
        string evidenceId,
        ClaimsPrincipal user);

    Task<WorkflowResult<bool>> SoftDeleteEvidenceAsync(
        string evidenceId,
        ClaimsPrincipal user);

    /// <summary>
    /// Validates that at least one active, physically present ResolutionEvidence attachment exists
    /// for the complaint (optionally scoped to the assigned department and uploaded on/after a
    /// reopening/rework timestamp so stale pre-dispute/pre-reopen evidence cannot satisfy rework).
    /// </summary>
    Task<ResolutionEvidenceValidationResult> ValidateResolutionEvidenceExistsAsync(
        string complaintId,
        string? requiredDepartmentId = null,
        DateTime? requiredUploadedAfterUtc = null);
}
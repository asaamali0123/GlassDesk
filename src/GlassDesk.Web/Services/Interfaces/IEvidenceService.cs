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
    /// <summary>
    /// Validates a batch of uploaded files (count, size, extension, magic-byte signature)
    /// prior to persisting a complaint or attaching evidence.
    /// </summary>
    WorkflowResult<bool> ValidateUploadBatch(IReadOnlyList<IFormFile>? files);

    /// <summary>
    /// Uploads one or more evidence files for an existing complaint after verifying
    /// role, workflow status, ownership, department claims, file limits, and magic bytes.
    /// </summary>
    Task<WorkflowResult<List<EvidenceAttachment>>> UploadEvidenceAsync(
        UploadEvidenceInput input,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists evidence metadata visible to the authenticated user for the given complaint.
    /// Citizens never receive IsInternal attachments; Administrators have no automatic access.
    /// </summary>
    Task<WorkflowResult<List<EvidenceAttachment>>> GetVisibleEvidenceForComplaintAsync(
        string complaintId,
        ClaimsPrincipal user);

    /// <summary>
    /// Authorizes download access for a single evidence attachment and opens a read stream
    /// from protected local storage without exposing physical paths.
    /// </summary>
    Task<EvidenceDownloadResult> GetAuthorizedDownloadAsync(
        string evidenceId,
        ClaimsPrincipal user);

    /// <summary>
    /// Soft-deletes an evidence attachment while preserving audit history and removing or retaining safety checks.
    /// </summary>
    Task<WorkflowResult<bool>> SoftDeleteEvidenceAsync(
        string evidenceId,
        ClaimsPrincipal user);

    /// <summary>
    /// Reusable server-side validation for Module 4: confirms at least one active, physically present
    /// ResolutionEvidence file exists for the complaint (optionally scoped to the assigned department).
    /// </summary>
    Task<ResolutionEvidenceValidationResult> ValidateResolutionEvidenceExistsAsync(
        string complaintId,
        string? requiredDepartmentId = null);
}
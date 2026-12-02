using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Services.Implementations;

public class EvidenceService : IEvidenceService
{
    private readonly GlassDeskDbContext _context;
    private readonly IProtectedEvidenceStorage _storage;
    private readonly EvidenceStorageSettings _settings;
    private readonly ILogger<EvidenceService> _logger;

    private static readonly Dictionary<string, string> AllowedExtensionsToMime = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
        [".pdf"] = "application/pdf"
    };

    private static readonly ComplaintStatus[] CitizenUploadPermittedStatuses =
    {
        ComplaintStatus.Submitted,
        ComplaintStatus.UnderVerification,
        ComplaintStatus.VerifiedAssigned,
        ComplaintStatus.Transferred,
        ComplaintStatus.InProgress
    };

    public EvidenceService(
        GlassDeskDbContext context,
        IProtectedEvidenceStorage storage,
        IOptions<EvidenceStorageSettings> settings,
        ILogger<EvidenceService> logger)
    {
        _context = context;
        _storage = storage;
        _settings = settings.Value;
        _logger = logger;
    }

    public WorkflowResult<bool> ValidateUploadBatch(IReadOnlyList<IFormFile>? files)
    {
        if (files == null || files.Count == 0)
        {
            return WorkflowResult<bool>.Ok(true);
        }

        if (files.Count > _settings.MaxFilesPerRequest)
        {
            return WorkflowResult<bool>.Fail(
                $"Validation error: You can upload at most {_settings.MaxFilesPerRequest} evidence files per request.");
        }

        foreach (var file in files)
        {
            var singleCheck = ValidateSingleFile(file);
            if (!singleCheck.Success)
            {
                return WorkflowResult<bool>.Fail(singleCheck.ErrorMessage ?? "Invalid evidence file.");
            }
        }

        return WorkflowResult<bool>.Ok(true);
    }

    public async Task<WorkflowResult<List<EvidenceAttachment>>> UploadEvidenceAsync(
        UploadEvidenceInput input,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default)
    {
        // 1. Validate file batch presence & security rules first
        if (input.Files == null || input.Files.Count == 0)
        {
            return WorkflowResult<List<EvidenceAttachment>>.Fail("Please select at least one evidence file to upload.");
        }

        var batchCheck = ValidateUploadBatch(input.Files);
        if (!batchCheck.Success)
        {
            return WorkflowResult<List<EvidenceAttachment>>.Fail(batchCheck.ErrorMessage!);
        }

        if (!string.IsNullOrWhiteSpace(input.Caption) && input.Caption.Trim().Length > 300)
        {
            return WorkflowResult<List<EvidenceAttachment>>.Fail("Validation error: Evidence caption cannot exceed 300 characters.");
        }

        // 2. Lookup complaint safely
        var complaint = await FindComplaintSafelyAsync(input.ComplaintId);
        if (complaint == null)
        {
            return WorkflowResult<List<EvidenceAttachment>>.Fail("Complaint was not found.");
        }

        // 3. Enforce role, ownership, workflow status, and classification rules
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return WorkflowResult<List<EvidenceAttachment>>.Fail("Authentication error: User identifier could not be verified.");
        }

        var actorName = user.Identity?.Name ?? "User";
        UserRole actorRole;
        bool effectiveIsInternal;
        string? deptId = null;
        string? deptName = null;

        if (user.IsInRole(UserRole.Citizen.ToString()))
        {
            actorRole = UserRole.Citizen;

            if (complaint.CitizenId != userId)
            {
                return WorkflowResult<List<EvidenceAttachment>>.Fail("Unauthorized: You can only upload evidence to your own complaints.");
            }

            if (!CitizenUploadPermittedStatuses.Contains(complaint.Status))
            {
                return WorkflowResult<List<EvidenceAttachment>>.Fail(
                    $"Upload not permitted: Citizens cannot upload evidence when complaint status is '{complaint.Status}'.");
            }

            if (input.EvidenceType != EvidenceType.CitizenInitial && input.EvidenceType != EvidenceType.CitizenFollowUp)
            {
                return WorkflowResult<List<EvidenceAttachment>>.Fail("Unauthorized: Citizens may only upload citizen supporting evidence.");
            }

            // Citizens cannot create internal staff-only evidence
            effectiveIsInternal = false;
        }
        else if (user.IsInRole(UserRole.DepartmentOfficer.ToString()))
        {
            actorRole = UserRole.DepartmentOfficer;
            deptId = user.FindFirstValue("DepartmentId");
            deptName = user.FindFirstValue("DepartmentName");

            if (string.IsNullOrEmpty(deptId))
            {
                return WorkflowResult<List<EvidenceAttachment>>.Fail("Unauthorized: Officer is not assigned to any department.");
            }

            if (complaint.AssignedDepartmentId != deptId)
            {
                _logger.LogWarning(
                    "Cross-department evidence upload rejected: Officer from dept {OfficerDept} tried uploading to complaint {PublicId} assigned to {AssignedDept}.",
                    deptId, complaint.PublicComplaintId, complaint.AssignedDepartmentId);
                return WorkflowResult<List<EvidenceAttachment>>.Fail("Unauthorized: This complaint is assigned to another department.");
            }

            if (complaint.Status == ComplaintStatus.Transferred)
            {
                return WorkflowResult<List<EvidenceAttachment>>.Fail(
                    "Invalid workflow action: Transferred complaints must be acknowledged by your department before uploading evidence.");
            }

            if (complaint.Status != ComplaintStatus.VerifiedAssigned && complaint.Status != ComplaintStatus.InProgress)
            {
                return WorkflowResult<List<EvidenceAttachment>>.Fail(
                    $"Invalid workflow action: Department evidence can only be uploaded when status is 'VerifiedAssigned' or 'InProgress'. Current status: '{complaint.Status}'.");
            }

            if (input.EvidenceType != EvidenceType.DepartmentOperational && input.EvidenceType != EvidenceType.ResolutionEvidence)
            {
                return WorkflowResult<List<EvidenceAttachment>>.Fail("Invalid evidence classification for Department Officer.");
            }

            // Resolution evidence is citizen-visible by design for Module 4 review; operational evidence honors IsInternal flag
            effectiveIsInternal = input.EvidenceType == EvidenceType.DepartmentOperational && input.IsInternal;
        }
        else
        {
            // VerificationOfficer, Supervisor, Administrator cannot upload via Module 3
            return WorkflowResult<List<EvidenceAttachment>>.Fail("Unauthorized: Your role is not permitted to upload complaint evidence.");
        }

        // 4. Enforce per-complaint total active attachment cap
        var existingActiveCount = await _context.EvidenceAttachments.CountDocumentsAsync(
            e => e.ComplaintId == complaint.Id && !e.IsDeleted,
            cancellationToken: cancellationToken);

        if (existingActiveCount + input.Files.Count > _settings.MaxFilesPerComplaint)
        {
            return WorkflowResult<List<EvidenceAttachment>>.Fail(
                $"Upload limit exceeded: A complaint may have at most {_settings.MaxFilesPerComplaint} evidence files (currently {existingActiveCount}).");
        }

        // 5. Persist files safely to protected storage outside wwwroot
        var now = DateTime.UtcNow;
        var cleanCaption = string.IsNullOrWhiteSpace(input.Caption) ? null : input.Caption.Trim();
        var attachments = new List<EvidenceAttachment>();
        var savedPathsForRollback = new List<string>();

        try
        {
            foreach (var file in input.Files)
            {
                var validated = ValidateSingleFile(file);
                if (!validated.Success)
                {
                    CleanupFiles(savedPathsForRollback);
                    return WorkflowResult<List<EvidenceAttachment>>.Fail(validated.ErrorMessage ?? "Invalid evidence file.");
                }

                var (sanitizedOriginalName, normalizedExt, verifiedMime) = validated.Value;

                await using var stream = file.OpenReadStream();
                var (storedFileName, relativeStoragePath, sha256Hash) = await _storage.SaveFileAsync(
                    complaint.Id,
                    stream,
                    normalizedExt,
                    cancellationToken);

                savedPathsForRollback.Add(relativeStoragePath);

                attachments.Add(new EvidenceAttachment
                {
                    Id = ObjectId.GenerateNewId().ToString(),
                    ComplaintId = complaint.Id,
                    PublicComplaintId = complaint.PublicComplaintId,
                    EvidenceType = input.EvidenceType,
                    IsInternal = effectiveIsInternal,
                    OriginalFileName = sanitizedOriginalName,
                    StoredFileName = storedFileName,
                    RelativeStoragePath = relativeStoragePath,
                    ContentType = verifiedMime,
                    FileExtension = normalizedExt,
                    FileSizeBytes = file.Length,
                    Sha256Hash = sha256Hash,
                    UploadedByUserId = userId,
                    UploadedByName = actorName,
                    UploadedByRole = actorRole,
                    DepartmentId = deptId,
                    DepartmentName = deptName,
                    Caption = cleanCaption,
                    IsDeleted = false,
                    UploadedAtUtc = now
                });
            }

            // 6. Persist metadata records in MongoDB
            await _context.EvidenceAttachments.InsertManyAsync(attachments, cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist evidence files/metadata for complaint {PublicId}. Rolling back disk files.", complaint.PublicComplaintId);
            CleanupFiles(savedPathsForRollback);
            return WorkflowResult<List<EvidenceAttachment>>.Fail("An error occurred while securely storing the evidence files. Please try again.");
        }

        // 7. Record immutable ComplaintAction & update Complaint.UpdatedAtUtc (Status unchanged)
        var fileSummaryList = string.Join(", ", attachments.Select(a => a.OriginalFileName));
        var typeLabel = FormatEvidenceTypeLabel(input.EvidenceType);

        string publicSummary;
        string reason;
        string? internalNotes;

        if (effectiveIsInternal)
        {
            publicSummary = "Internal operational documentation attached by department staff.";
            reason = publicSummary; // Keep identical so citizen views never display internal details
            internalNotes = $"Internal evidence uploaded ({typeLabel}): {fileSummaryList}." +
                            (cleanCaption != null ? $" Caption: {cleanCaption}" : string.Empty);
        }
        else
        {
            publicSummary = $"{attachments.Count} evidence file(s) uploaded ({typeLabel}): {fileSummaryList}.";
            reason = cleanCaption ?? publicSummary;
            internalNotes = null;
        }

        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Evidence Uploaded",
            ActorId = userId,
            ActorName = actorName,
            ActorRole = actorRole,
            FromStatus = complaint.Status,
            ToStatus = complaint.Status,
            Reason = reason,
            PublicSummary = publicSummary,
            InternalNotes = internalNotes,
            TimestampUtc = now
        };

        var previousUpdatedAt = complaint.UpdatedAtUtc;
        try
        {
            await _context.Complaints.UpdateOneAsync(
                c => c.Id == complaint.Id,
                Builders<Complaint>.Update.Set(c => c.UpdatedAtUtc, now),
                cancellationToken: cancellationToken);

            await _context.ComplaintActions.InsertOneAsync(action, cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to record evidence upload audit action for {PublicId}. Rolling back metadata & files.", complaint.PublicComplaintId);
            var insertedIds = attachments.Select(a => a.Id).ToList();
            await _context.EvidenceAttachments.DeleteManyAsync(e => insertedIds.Contains(e.Id), CancellationToken.None);
            await _context.Complaints.UpdateOneAsync(
                c => c.Id == complaint.Id,
                Builders<Complaint>.Update.Set(c => c.UpdatedAtUtc, previousUpdatedAt),
                cancellationToken: CancellationToken.None);
            CleanupFiles(savedPathsForRollback);
            return WorkflowResult<List<EvidenceAttachment>>.Fail("A consistency error occurred while logging the evidence audit history. Upload rolled back.");
        }

        _logger.LogInformation(
            "Uploaded {Count} protected evidence file(s) ({Type}, IsInternal={IsInternal}) for complaint {PublicId} by {Role} {UserId}.",
            attachments.Count, input.EvidenceType, effectiveIsInternal, complaint.PublicComplaintId, actorRole, userId);

        return WorkflowResult<List<EvidenceAttachment>>.Ok(attachments);
    }

    public async Task<WorkflowResult<List<EvidenceAttachment>>> GetVisibleEvidenceForComplaintAsync(
        string complaintId,
        ClaimsPrincipal user)
    {
        var complaint = await FindComplaintSafelyAsync(complaintId);
        if (complaint == null)
        {
            return WorkflowResult<List<EvidenceAttachment>>.Fail("Complaint was not found.");
        }

        var access = CheckReadAuthorization(complaint, user, includeInternal: out var includeInternal);
        if (!access.Success)
        {
            return WorkflowResult<List<EvidenceAttachment>>.Fail(access.ErrorMessage!);
        }

        var filter = includeInternal
            ? Builders<EvidenceAttachment>.Filter.And(
                Builders<EvidenceAttachment>.Filter.Eq(e => e.ComplaintId, complaint.Id),
                Builders<EvidenceAttachment>.Filter.Eq(e => e.IsDeleted, false))
            : Builders<EvidenceAttachment>.Filter.And(
                Builders<EvidenceAttachment>.Filter.Eq(e => e.ComplaintId, complaint.Id),
                Builders<EvidenceAttachment>.Filter.Eq(e => e.IsDeleted, false),
                Builders<EvidenceAttachment>.Filter.Eq(e => e.IsInternal, false));

        var items = await _context.EvidenceAttachments
            .Find(filter)
            .SortByDescending(e => e.UploadedAtUtc)
            .ToListAsync();

        return WorkflowResult<List<EvidenceAttachment>>.Ok(items);
    }

    public async Task<EvidenceDownloadResult> GetAuthorizedDownloadAsync(string evidenceId, ClaimsPrincipal user)
    {
        if (string.IsNullOrWhiteSpace(evidenceId) || !ObjectId.TryParse(evidenceId, out _))
        {
            return new EvidenceDownloadResult(false, StatusCodes.Status404NotFound, "Evidence attachment not found.", null, null, null);
        }

        var attachment = await _context.EvidenceAttachments
            .Find(e => e.Id == evidenceId && !e.IsDeleted)
            .FirstOrDefaultAsync();

        if (attachment == null)
        {
            return new EvidenceDownloadResult(false, StatusCodes.Status404NotFound, "Evidence attachment not found.", null, null, null);
        }

        var complaint = await _context.Complaints
            .Find(c => c.Id == attachment.ComplaintId)
            .FirstOrDefaultAsync();

        if (complaint == null)
        {
            return new EvidenceDownloadResult(false, StatusCodes.Status404NotFound, "Associated complaint not found.", null, null, null);
        }

        var access = CheckReadAuthorization(complaint, user, includeInternal: out var includeInternal);
        if (!access.Success)
        {
            return new EvidenceDownloadResult(false, StatusCodes.Status403Forbidden, access.ErrorMessage, null, null, null);
        }

        if (attachment.IsInternal && !includeInternal)
        {
            return new EvidenceDownloadResult(
                false,
                StatusCodes.Status403Forbidden,
                "Unauthorized: Internal staff evidence cannot be accessed by citizens.",
                null,
                null,
                null);
        }

        var stream = _storage.OpenRead(attachment.RelativeStoragePath);
        if (stream == null)
        {
            _logger.LogError(
                "Missing physical evidence file on protected storage for attachment {EvidenceId} on complaint {PublicId}.",
                attachment.Id, attachment.PublicComplaintId);
            return new EvidenceDownloadResult(
                false,
                StatusCodes.Status404NotFound,
                "The requested evidence file is no longer available in protected storage.",
                null,
                null,
                null);
        }

        return new EvidenceDownloadResult(
            true,
            StatusCodes.Status200OK,
            null,
            stream,
            attachment.ContentType,
            attachment.OriginalFileName);
    }

    public async Task<WorkflowResult<bool>> SoftDeleteEvidenceAsync(string evidenceId, ClaimsPrincipal user)
    {
        if (string.IsNullOrWhiteSpace(evidenceId) || !ObjectId.TryParse(evidenceId, out _))
        {
            return WorkflowResult<bool>.Fail("Evidence attachment was not found.");
        }

        var attachment = await _context.EvidenceAttachments
            .Find(e => e.Id == evidenceId && !e.IsDeleted)
            .FirstOrDefaultAsync();

        if (attachment == null)
        {
            return WorkflowResult<bool>.Fail("Evidence attachment was not found.");
        }

        var complaint = await _context.Complaints
            .Find(c => c.Id == attachment.ComplaintId)
            .FirstOrDefaultAsync();

        if (complaint == null)
        {
            return WorkflowResult<bool>.Fail("Associated complaint was not found.");
        }

        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return WorkflowResult<bool>.Fail("Authentication error.");
        }

        bool authorized = false;
        UserRole actorRole = UserRole.Citizen;

        if (user.IsInRole(UserRole.Citizen.ToString()))
        {
            actorRole = UserRole.Citizen;
            authorized = complaint.CitizenId == userId
                         && attachment.UploadedByUserId == userId
                         && !attachment.IsInternal
                         && (complaint.Status == ComplaintStatus.Submitted || complaint.Status == ComplaintStatus.UnderVerification);
        }
        else if (user.IsInRole(UserRole.DepartmentOfficer.ToString()))
        {
            actorRole = UserRole.DepartmentOfficer;
            var deptId = user.FindFirstValue("DepartmentId");
            authorized = !string.IsNullOrEmpty(deptId)
                         && complaint.AssignedDepartmentId == deptId
                         && attachment.DepartmentId == deptId
                         && (complaint.Status == ComplaintStatus.VerifiedAssigned || complaint.Status == ComplaintStatus.InProgress);
        }

        if (!authorized)
        {
            return WorkflowResult<bool>.Fail("Unauthorized: You are not permitted to remove this evidence attachment.");
        }

        var now = DateTime.UtcNow;
        var updateResult = await _context.EvidenceAttachments.UpdateOneAsync(
            e => e.Id == attachment.Id && !e.IsDeleted,
            Builders<EvidenceAttachment>.Update
                .Set(e => e.IsDeleted, true)
                .Set(e => e.DeletedAtUtc, now)
                .Set(e => e.DeletedByUserId, userId));

        if (updateResult.ModifiedCount == 0)
        {
            return WorkflowResult<bool>.Fail("Evidence attachment was already removed.");
        }

        // Remove physical file from protected storage while preserving immutable audit history
        _storage.DeleteIfExists(attachment.RelativeStoragePath);

        var actorName = user.Identity?.Name ?? "User";
        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Evidence Removed",
            ActorId = userId,
            ActorName = actorName,
            ActorRole = actorRole,
            FromStatus = complaint.Status,
            ToStatus = complaint.Status,
            Reason = attachment.IsInternal
                ? "Internal operational attachment removed by department staff."
                : $"Evidence attachment removed: {attachment.OriginalFileName}.",
            PublicSummary = attachment.IsInternal
                ? "Internal operational attachment removed by department staff."
                : $"Evidence attachment removed: {attachment.OriginalFileName}.",
            InternalNotes = attachment.IsInternal ? $"Removed internal file: {attachment.OriginalFileName}" : null,
            TimestampUtc = now
        };

        await _context.ComplaintActions.InsertOneAsync(action);
        return WorkflowResult<bool>.Ok(true);
    }

    public async Task<ResolutionEvidenceValidationResult> ValidateResolutionEvidenceExistsAsync(
        string complaintId,
        string? requiredDepartmentId = null)
    {
        var complaint = await FindComplaintSafelyAsync(complaintId);
        if (complaint == null)
        {
            return new ResolutionEvidenceValidationResult(false, 0, "Complaint was not found.");
        }

        if (!string.IsNullOrWhiteSpace(requiredDepartmentId) && complaint.AssignedDepartmentId != requiredDepartmentId)
        {
            return new ResolutionEvidenceValidationResult(
                false,
                0,
                "Unauthorized: Complaint is not currently assigned to the specified department.");
        }

        var filter = !string.IsNullOrWhiteSpace(requiredDepartmentId)
            ? Builders<EvidenceAttachment>.Filter.And(
                Builders<EvidenceAttachment>.Filter.Eq(e => e.ComplaintId, complaint.Id),
                Builders<EvidenceAttachment>.Filter.Eq(e => e.EvidenceType, EvidenceType.ResolutionEvidence),
                Builders<EvidenceAttachment>.Filter.Eq(e => e.DepartmentId, requiredDepartmentId),
                Builders<EvidenceAttachment>.Filter.Eq(e => e.IsDeleted, false))
            : Builders<EvidenceAttachment>.Filter.And(
                Builders<EvidenceAttachment>.Filter.Eq(e => e.ComplaintId, complaint.Id),
                Builders<EvidenceAttachment>.Filter.Eq(e => e.EvidenceType, EvidenceType.ResolutionEvidence),
                Builders<EvidenceAttachment>.Filter.Eq(e => e.IsDeleted, false));

        var resolutionAttachments = await _context.EvidenceAttachments
            .Find(filter)
            .ToListAsync();

        if (resolutionAttachments.Count == 0)
        {
            return new ResolutionEvidenceValidationResult(
                false,
                0,
                "Resolution evidence is mandatory: At least one Resolution Evidence file must be uploaded before submitting a claimed resolution.");
        }

        var physicallyPresentCount = resolutionAttachments.Count(a =>
            a.FileSizeBytes > 0 && _storage.FileExists(a.RelativeStoragePath));

        if (physicallyPresentCount == 0)
        {
            return new ResolutionEvidenceValidationResult(
                false,
                0,
                "Resolution evidence file is missing or unreadable in protected storage. Please upload valid resolution evidence.");
        }

        return new ResolutionEvidenceValidationResult(true, physicallyPresentCount, null);
    }

    private WorkflowResult<bool> CheckReadAuthorization(Complaint complaint, ClaimsPrincipal user, out bool includeInternal)
    {
        includeInternal = false;
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return WorkflowResult<bool>.Fail("Unauthorized: User identity could not be verified.");
        }

        // Administrator does NOT automatically receive evidence access
        if (user.IsInRole(UserRole.Administrator.ToString()) &&
            !user.IsInRole(UserRole.Supervisor.ToString()) &&
            !user.IsInRole(UserRole.DepartmentOfficer.ToString()) &&
            !user.IsInRole(UserRole.VerificationOfficer.ToString()) &&
            !user.IsInRole(UserRole.Citizen.ToString()))
        {
            return WorkflowResult<bool>.Fail("Unauthorized: Administrators do not have automatic access to complaint evidence.");
        }

        if (user.IsInRole(UserRole.Supervisor.ToString()))
        {
            includeInternal = true;
            return WorkflowResult<bool>.Ok(true);
        }

        if (user.IsInRole(UserRole.DepartmentOfficer.ToString()))
        {
            var deptId = user.FindFirstValue("DepartmentId");
            if (string.IsNullOrEmpty(deptId) || complaint.AssignedDepartmentId != deptId)
            {
                return WorkflowResult<bool>.Fail("Unauthorized: This complaint is assigned to another department.");
            }

            includeInternal = true;
            return WorkflowResult<bool>.Ok(true);
        }

        if (user.IsInRole(UserRole.VerificationOfficer.ToString()))
        {
            if (complaint.Status != ComplaintStatus.Submitted && complaint.Status != ComplaintStatus.UnderVerification)
            {
                return WorkflowResult<bool>.Fail(
                    "Unauthorized: Verification Officers may only view evidence during active verification triage.");
            }

            includeInternal = false;
            return WorkflowResult<bool>.Ok(true);
        }

        if (user.IsInRole(UserRole.Citizen.ToString()))
        {
            if (complaint.CitizenId != userId)
            {
                return WorkflowResult<bool>.Fail("Unauthorized: Citizens may only access evidence for their own complaints.");
            }

            includeInternal = false;
            return WorkflowResult<bool>.Ok(true);
        }

        return WorkflowResult<bool>.Fail("Unauthorized: Access to complaint evidence denied.");
    }

    private WorkflowResult<(string SanitizedName, string NormalizedExt, string VerifiedMime)> ValidateSingleFile(IFormFile? file)
    {
        if (file == null || file.Length <= 0)
        {
            return WorkflowResult<(string, string, string)>.Fail("Validation error: Empty files cannot be uploaded.");
        }

        if (file.Length > _settings.MaxFileSizeBytes)
        {
            var maxMb = _settings.MaxFileSizeBytes / (1024 * 1024);
            return WorkflowResult<(string, string, string)>.Fail(
                $"Validation error: File '{SanitizeDisplayFileName(file.FileName)}' exceeds the maximum allowed size of {maxMb} MB.");
        }

        if (string.IsNullOrWhiteSpace(file.FileName) || file.FileName.Contains('\0'))
        {
            return WorkflowResult<(string, string, string)>.Fail("Validation error: Invalid filename.");
        }

        var sanitizedName = SanitizeDisplayFileName(file.FileName);
        var ext = Path.GetExtension(sanitizedName);

        if (string.IsNullOrWhiteSpace(ext) || !AllowedExtensionsToMime.TryGetValue(ext, out var expectedMime))
        {
            return WorkflowResult<(string, string, string)>.Fail(
                $"Validation error: File type '{(string.IsNullOrWhiteSpace(ext) ? "unknown" : ext)}' is not allowed. Permitted types: .jpg, .jpeg, .png, .webp, .pdf.");
        }

        var normalizedExt = ext.ToLowerInvariant();

        // Validate actual file signature (magic bytes) — never trust browser ContentType
        try
        {
            using var stream = file.OpenReadStream();
            var header = new byte[16];
            var bytesRead = ReadHeaderBytes(stream, header);

            if (!MatchesMagicBytes(normalizedExt, header, bytesRead))
            {
                return WorkflowResult<(string, string, string)>.Fail(
                    $"Security validation failed: The contents of '{sanitizedName}' do not match a valid {normalizedExt} file signature.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to inspect file header for uploaded file {FileName}.", sanitizedName);
            return WorkflowResult<(string, string, string)>.Fail(
                $"Validation error: Could not read file '{sanitizedName}'.");
        }

        return WorkflowResult<(string, string, string)>.Ok((sanitizedName, normalizedExt, expectedMime));
    }

    private static int ReadHeaderBytes(Stream stream, byte[] buffer)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        var totalRead = 0;
        while (totalRead < buffer.Length)
        {
            var read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
            if (read <= 0)
            {
                break;
            }
            totalRead += read;
        }

        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        return totalRead;
    }

    private static bool MatchesMagicBytes(string normalizedExt, byte[] header, int bytesRead)
    {
        return normalizedExt switch
        {
            ".jpg" or ".jpeg" => bytesRead >= 3 &&
                                 header[0] == 0xFF &&
                                 header[1] == 0xD8 &&
                                 header[2] == 0xFF,

            ".png" => bytesRead >= 8 &&
                      header[0] == 0x89 &&
                      header[1] == 0x50 &&
                      header[2] == 0x4E &&
                      header[3] == 0x47 &&
                      header[4] == 0x0D &&
                      header[5] == 0x0A &&
                      header[6] == 0x1A &&
                      header[7] == 0x0A,

            ".webp" => bytesRead >= 12 &&
                       header[0] == 0x52 && // R
                       header[1] == 0x49 && // I
                       header[2] == 0x46 && // F
                       header[3] == 0x46 && // F
                       header[8] == 0x57 && // W
                       header[9] == 0x45 && // E
                       header[10] == 0x42 && // B
                       header[11] == 0x50,   // P

            ".pdf" => bytesRead >= 5 &&
                      header[0] == 0x25 && // %
                      header[1] == 0x50 && // P
                      header[2] == 0x44 && // D
                      header[3] == 0x46 && // F
                      header[4] == 0x2D,   // -

            _ => false
        };
    }

    private static string SanitizeDisplayFileName(string rawFileName)
    {
        var baseName = Path.GetFileName(rawFileName.Replace('\\', '/').Trim());
        if (string.IsNullOrWhiteSpace(baseName))
        {
            return "evidence";
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        var cleaned = new string(baseName.Where(ch => !invalidChars.Contains(ch) && !char.IsControl(ch)).ToArray());

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return "evidence";
        }

        if (cleaned.Length > 120)
        {
            var ext = Path.GetExtension(cleaned);
            var stem = Path.GetFileNameWithoutExtension(cleaned);
            var maxStem = Math.Max(1, 120 - ext.Length);
            cleaned = stem[..Math.Min(stem.Length, maxStem)] + ext;
        }

        return cleaned;
    }

    private static string FormatEvidenceTypeLabel(EvidenceType type) => type switch
    {
        EvidenceType.CitizenInitial => "Citizen Initial Evidence",
        EvidenceType.CitizenFollowUp => "Citizen Follow-Up Evidence",
        EvidenceType.DepartmentOperational => "Department Operational Evidence",
        EvidenceType.ResolutionEvidence => "Resolution Evidence",
        _ => type.ToString()
    };

    private async Task<Complaint?> FindComplaintSafelyAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var complaint = await _context.Complaints
            .Find(c => c.PublicComplaintId == id)
            .FirstOrDefaultAsync();

        if (complaint == null && ObjectId.TryParse(id, out _))
        {
            complaint = await _context.Complaints
                .Find(c => c.Id == id)
                .FirstOrDefaultAsync();
        }

        return complaint;
    }

    private void CleanupFiles(IEnumerable<string> relativePaths)
    {
        foreach (var path in relativePaths)
        {
            try
            {
                _storage.DeleteIfExists(path);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Rollback cleanup failed for protected evidence path.");
            }
        }
    }
}
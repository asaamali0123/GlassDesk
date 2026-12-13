using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Services.Dsa;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Services.Implementations;

public class ComplaintWorkflowService : IComplaintWorkflowService
{
    private readonly GlassDeskDbContext _context;
    private readonly ILogger<ComplaintWorkflowService> _logger;
    private readonly INotificationService? _notificationService;
    private readonly IEvidenceService? _evidenceService;
    private readonly IPublicComplaintDictionaryCache? _dictionaryCache;
    private readonly TimeProvider _timeProvider;
    private readonly ISlaService _slaService;
    private const int MaxPublicIdGenerationAttempts = 5;
    private const int CitizenReviewWindowDays = 7;

    private static readonly ComplaintStatus[] ClosedOutcomeStatuses =
    {
        ComplaintStatus.ResolvedCitizenConfirmed,
        ComplaintStatus.ClosedNoCitizenResponse,
        ComplaintStatus.ResolvedSupervisorUpheld
    };

    public ComplaintWorkflowService(
        GlassDeskDbContext context,
        ILogger<ComplaintWorkflowService> logger,
        INotificationService? notificationService = null,
        IEvidenceService? evidenceService = null,
        IPublicComplaintDictionaryCache? dictionaryCache = null,
        TimeProvider? timeProvider = null,
        ISlaService? slaService = null)
    {
        _context = context;
        _logger = logger;
        _notificationService = notificationService;
        _evidenceService = evidenceService;
        _dictionaryCache = dictionaryCache;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _slaService = slaService ?? new SlaService(
            context,
            NullLogger<SlaService>.Instance,
            notificationService,
            null,
            _timeProvider);
    }

    public async Task<WorkflowResult<Complaint>> SubmitComplaintAsync(SubmitComplaintInput input, ClaimsPrincipal citizenUser)
    {
        if (!citizenUser.IsInRole(UserRole.Citizen.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only registered citizens may submit civic complaints.");
        }

        var citizenId = citizenUser.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(citizenId))
        {
            return WorkflowResult<Complaint>.Fail("Authentication error: Citizen identifier could not be verified.");
        }

        var citizenName = citizenUser.Identity?.Name ?? "Citizen";
        var citizenEmail = citizenUser.FindFirstValue(ClaimTypes.Email) ?? string.Empty;

        if (!ObjectId.TryParse(input.CategoryId, out _))
        {
            return WorkflowResult<Complaint>.Fail("Selected civic category is invalid or currently inactive.");
        }

        var category = await _context.Categories
            .Find(c => c.Id == input.CategoryId && c.IsActive)
            .FirstOrDefaultAsync();

        if (category == null)
        {
            return WorkflowResult<Complaint>.Fail("Selected civic category is invalid or currently inactive.");
        }

        var now = UtcNow();
        var complaint = new Complaint
        {
            Id = ObjectId.GenerateNewId().ToString(),
            CitizenId = citizenId,
            CitizenFullName = citizenName,
            CitizenEmail = citizenEmail,
            Title = input.Title.Trim(),
            Description = input.Description.Trim(),
            ApproximateArea = input.ApproximateArea.Trim(),
            CategoryId = category.Id,
            CategoryName = category.Name,
            CitizenUrgency = input.CitizenUrgency,
            Status = ComplaintStatus.Submitted,
            AssignedDepartmentId = null,
            AssignedDepartmentName = null,
            CreatedAtUtc = now
        };

        var initialAction = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            ActionType = "Submission",
            ActorId = citizenId,
            ActorName = citizenName,
            ActorRole = UserRole.Citizen,
            FromStatus = null,
            ToStatus = ComplaintStatus.Submitted,
            Reason = "Initial complaint filed by citizen.",
            PublicSummary = $"Complaint filed under category '{category.Name}'. Awaiting verification.",
            TimestampUtc = now
        };

        var inserted = false;
        var attempts = 0;

        while (!inserted && attempts < MaxPublicIdGenerationAttempts)
        {
            attempts++;
            var candidatePublicId = PublicIdGenerator.Generate();
            complaint.PublicComplaintId = candidatePublicId;
            initialAction.PublicComplaintId = candidatePublicId;

            try
            {
                await _context.Complaints.InsertOneAsync(complaint);

                try
                {
                    await _context.ComplaintActions.InsertOneAsync(initialAction);
                    inserted = true;
                }
                catch (Exception actionEx)
                {
                    _logger.LogError(actionEx, "Failed to insert initial action. Rolling back complaint {Id}.", complaint.Id);
                    await _context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
                    return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording the action history. Submission cancelled.");
                }
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                _logger.LogWarning("Collision on Public Complaint ID {PublicId} (attempt {Attempt}). Regenerating...", candidatePublicId, attempts);
                complaint.Id = ObjectId.GenerateNewId().ToString();
                initialAction.Id = ObjectId.GenerateNewId().ToString();
                initialAction.ComplaintId = complaint.Id;
            }
        }

        if (!inserted)
        {
            _logger.LogError("Failed to generate a unique Public Complaint ID after {MaxAttempts} attempts.", MaxPublicIdGenerationAttempts);
            return WorkflowResult<Complaint>.Fail("System was unable to allocate a unique public reference ticket. Please try again.");
        }

        _logger.LogInformation("Complaint {PublicId} successfully submitted and logged by Citizen {CitizenId}", complaint.PublicComplaintId, citizenId);
        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<WorkflowResult<Complaint>> VerifyAndAssignAsync(VerifyAndAssignInput input, ClaimsPrincipal verifierUser)
    {
        if (!verifierUser.IsInRole(UserRole.VerificationOfficer.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only Verification Officers are permitted to review and assign complaints.");
        }

        var verifierId = verifierUser.FindFirstValue(ClaimTypes.NameIdentifier);
        var verifierName = verifierUser.Identity?.Name ?? "Verification Officer";

        if (string.IsNullOrWhiteSpace(input.PriorityReason) || input.PriorityReason.Trim().Length < 5)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: A mandatory justification reason of at least 5 characters is required.");
        }

        if (!ObjectId.TryParse(input.ComplaintId, out _))
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        var complaint = await _context.Complaints
            .Find(c => c.Id == input.ComplaintId)
            .FirstOrDefaultAsync();

        if (complaint == null)
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        if (complaint.Status != ComplaintStatus.Submitted && complaint.Status != ComplaintStatus.UnderVerification)
        {
            _logger.LogWarning("Illegal transition rejected: Complaint {PublicId} is {Status}, cannot transition to VerifiedAssigned.",
                complaint.PublicComplaintId, complaint.Status);
            return WorkflowResult<Complaint>.Fail($"Invalid workflow action: Complaint {complaint.PublicComplaintId} is currently '{complaint.Status}' and cannot be re-verified.");
        }

        if (!ObjectId.TryParse(input.AssignedDepartmentId, out _))
        {
            return WorkflowResult<Complaint>.Fail("Selected department is invalid or currently inactive.");
        }

        var department = await _context.Departments
            .Find(d => d.Id == input.AssignedDepartmentId && d.IsActive)
            .FirstOrDefaultAsync();

        if (department == null)
        {
            return WorkflowResult<Complaint>.Fail("Selected department is invalid or currently inactive.");
        }

        var previousStatus = complaint.Status;
        var previousPriority = complaint.OfficialPriority;
        var previousReason = complaint.PriorityReason;
        var previousDeptId = complaint.AssignedDepartmentId;
        var previousDeptName = complaint.AssignedDepartmentName;
        var previousAssignedAt = complaint.AssignedAtUtc;
        var previousAckStart = complaint.AckSlaStartedAtUtc;
        var previousAckDeadline = complaint.AckDeadlineUtc;
        var previousResStart = complaint.ResolutionSlaStartedAtUtc;
        var previousResDeadline = complaint.ResolutionSlaDeadlineUtc;
        var previousPolicyVer = complaint.SlaPolicyVersion;
        var previousSlaPeriods = complaint.SlaPeriods;
        var previousUpdatedAt = complaint.UpdatedAtUtc;
        var now = UtcNow();

        var policy = await _slaService.GetActivePolicyAsync();
        var (ackDeadline, resDeadline, initialSlaPeriods) = _slaService.BuildInitialAssignmentSla(
            department.Id,
            department.Name,
            input.OfficialPriority,
            policy,
            now);

        var update = Builders<Complaint>.Update
            .Set(c => c.Status, ComplaintStatus.VerifiedAssigned)
            .Set(c => c.OfficialPriority, input.OfficialPriority)
            .Set(c => c.PriorityReason, input.PriorityReason.Trim())
            .Set(c => c.AssignedDepartmentId, department.Id)
            .Set(c => c.AssignedDepartmentName, department.Name)
            .Set(c => c.AssignedAtUtc, now)
            .Set(c => c.AckSlaStartedAtUtc, now)
            .Set(c => c.AckDeadlineUtc, ackDeadline)
            .Set(c => c.AckSlaMet, (bool?)null)
            .Set(c => c.ResolutionSlaStartedAtUtc, now)
            .Set(c => c.ResolutionSlaDeadlineUtc, resDeadline)
            .Set(c => c.ResolutionSlaStoppedAtUtc, (DateTime?)null)
            .Set(c => c.ResolutionSlaMet, (bool?)null)
            .Set(c => c.SlaPolicyVersion, policy.Version)
            .Set(c => c.SlaPeriods, initialSlaPeriods)
            .Set(c => c.UpdatedAtUtc, now);

        var updateResult = await _context.Complaints.UpdateOneAsync(
            c => c.Id == complaint.Id && (c.Status == ComplaintStatus.Submitted || c.Status == ComplaintStatus.UnderVerification),
            update
        );

        if (updateResult.ModifiedCount == 0)
        {
            _logger.LogWarning("Atomic verification CAS failed: Complaint {PublicId} status changed concurrently.", complaint.PublicComplaintId);
            return WorkflowResult<Complaint>.Fail("Verification failed: Complaint status has changed or was verified concurrently.");
        }

        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Verification & Routing",
            ActorId = verifierId ?? string.Empty,
            ActorName = verifierName,
            ActorRole = UserRole.VerificationOfficer,
            FromStatus = previousStatus,
            ToStatus = ComplaintStatus.VerifiedAssigned,
            Reason = input.PriorityReason.Trim(),
            PublicSummary = $"Complaint verified. Official priority set to '{input.OfficialPriority}' and routed to {department.Name}.",
            TimestampUtc = now
        };

        try
        {
            await _context.ComplaintActions.InsertOneAsync(action);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to insert timeline action for {PublicId}. Reverting complaint state.", complaint.PublicComplaintId);

            var rollback = Builders<Complaint>.Update
                .Set(c => c.Status, previousStatus)
                .Set(c => c.OfficialPriority, previousPriority)
                .Set(c => c.PriorityReason, previousReason)
                .Set(c => c.AssignedDepartmentId, previousDeptId)
                .Set(c => c.AssignedDepartmentName, previousDeptName)
                .Set(c => c.AssignedAtUtc, previousAssignedAt)
                .Set(c => c.AckSlaStartedAtUtc, previousAckStart)
                .Set(c => c.AckDeadlineUtc, previousAckDeadline)
                .Set(c => c.ResolutionSlaStartedAtUtc, previousResStart)
                .Set(c => c.ResolutionSlaDeadlineUtc, previousResDeadline)
                .Set(c => c.SlaPolicyVersion, previousPolicyVer)
                .Set(c => c.SlaPeriods, previousSlaPeriods)
                .Set(c => c.UpdatedAtUtc, previousUpdatedAt);

            await _context.Complaints.UpdateOneAsync(
                c => c.Id == complaint.Id && c.Status == ComplaintStatus.VerifiedAssigned && c.UpdatedAtUtc == now,
                rollback);
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording the action history. Verification was rolled back.");
        }

        complaint.Status = ComplaintStatus.VerifiedAssigned;
        complaint.OfficialPriority = input.OfficialPriority;
        complaint.PriorityReason = input.PriorityReason.Trim();
        complaint.AssignedDepartmentId = department.Id;
        complaint.AssignedDepartmentName = department.Name;
        complaint.AssignedAtUtc = now;
        complaint.AckSlaStartedAtUtc = now;
        complaint.AckDeadlineUtc = ackDeadline;
        complaint.AckSlaMet = null;
        complaint.ResolutionSlaStartedAtUtc = now;
        complaint.ResolutionSlaDeadlineUtc = resDeadline;
        complaint.ResolutionSlaStoppedAtUtc = null;
        complaint.ResolutionSlaMet = null;
        complaint.SlaPolicyVersion = policy.Version;
        complaint.SlaPeriods = initialSlaPeriods;
        complaint.UpdatedAtUtc = now;

        _dictionaryCache?.Invalidate(complaint.PublicComplaintId);

        _logger.LogInformation("Complaint {PublicId} successfully verified by {Verifier} and routed to {Dept}",
            complaint.PublicComplaintId, verifierName, department.Name);

        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<WorkflowResult<Complaint>> AcknowledgeComplaintAsync(AcknowledgeComplaintInput input, ClaimsPrincipal officerUser)
    {
        if (!officerUser.IsInRole(UserRole.DepartmentOfficer.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only Department Officers are permitted to acknowledge department complaints.");
        }

        var officerDeptId = officerUser.FindFirstValue("DepartmentId");
        if (string.IsNullOrEmpty(officerDeptId))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Officer is not assigned to any department.");
        }

        if (string.IsNullOrWhiteSpace(input.ComplaintId))
        {
            return WorkflowResult<Complaint>.Fail("Complaint identifier is required.");
        }

        Complaint? complaint = await FindComplaintSafelyAsync(input.ComplaintId);
        if (complaint == null)
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        if (complaint.AssignedDepartmentId != officerDeptId)
        {
            _logger.LogWarning("Cross-department acknowledgment rejected: Officer from dept {OfficerDept} attempted to acknowledge complaint {PublicId} assigned to {AssignedDept}.",
                officerDeptId, complaint.PublicComplaintId, complaint.AssignedDepartmentId);
            return WorkflowResult<Complaint>.Fail("Unauthorized: This complaint is assigned to another department.");
        }

        if (complaint.Status == ComplaintStatus.InProgress)
        {
            _logger.LogWarning("Repeated acknowledgment rejected: Complaint {PublicId} is already InProgress.", complaint.PublicComplaintId);
            return WorkflowResult<Complaint>.Fail($"Complaint {complaint.PublicComplaintId} has already been acknowledged and is currently InProgress.");
        }

        if (complaint.Status != ComplaintStatus.VerifiedAssigned &&
            complaint.Status != ComplaintStatus.Transferred &&
            complaint.Status != ComplaintStatus.Reopened)
        {
            _logger.LogWarning("Invalid acknowledgment transition: Complaint {PublicId} is in status {Status}.",
                complaint.PublicComplaintId, complaint.Status);
            return WorkflowResult<Complaint>.Fail(
                $"Invalid workflow action: Only complaints in 'VerifiedAssigned' status can be acknowledged (or 'Transferred' / 'Reopened' complaints). Current status: '{complaint.Status}'.");
        }

        var previousStatus = complaint.Status;
        var previousAcknowledgedAt = complaint.AcknowledgedAtUtc;
        var previousAckMet = complaint.AckSlaMet;
        var previousSlaPeriods = complaint.SlaPeriods;
        var previousUpdatedAt = complaint.UpdatedAtUtc;
        var now = UtcNow();

        var (updatedPeriods, ackMet) = _slaService.CloseActiveAcknowledgmentPeriod(complaint.SlaPeriods, now);
        bool? effectiveAckMet = complaint.AckDeadlineUtc.HasValue ? ackMet : previousAckMet;

        var update = Builders<Complaint>.Update
            .Set(c => c.Status, ComplaintStatus.InProgress)
            .Set(c => c.AcknowledgedAtUtc, now)
            .Set(c => c.AckSlaMet, effectiveAckMet)
            .Set(c => c.SlaPeriods, updatedPeriods)
            .Set(c => c.UpdatedAtUtc, now);

        var updateResult = await _context.Complaints.UpdateOneAsync(
            c => c.Id == complaint.Id
                 && c.AssignedDepartmentId == officerDeptId
                 && (c.Status == ComplaintStatus.VerifiedAssigned ||
                     c.Status == ComplaintStatus.Transferred ||
                     c.Status == ComplaintStatus.Reopened),
            update
        );

        if (updateResult.ModifiedCount == 0)
        {
            _logger.LogWarning("Atomic acknowledgment failed: Complaint {PublicId} status or department changed concurrently.",
                complaint.PublicComplaintId);
            return WorkflowResult<Complaint>.Fail("Acknowledgment failed: Complaint status has changed or was modified concurrently.");
        }

        var officerId = officerUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var officerName = officerUser.Identity?.Name ?? "Department Officer";
        var safePublicMessage = previousStatus switch
        {
            ComplaintStatus.Transferred => $"Transferred complaint acknowledged by {complaint.AssignedDepartmentName ?? "department"}. Investigation and operational work initiated.",
            ComplaintStatus.Reopened => $"Reopened complaint acknowledged by {complaint.AssignedDepartmentName ?? "department"}. Follow-up work initiated.",
            _ => $"Complaint acknowledged by {complaint.AssignedDepartmentName ?? "department"}. Investigation and operational work initiated."
        };

        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Department Acknowledgment",
            ActorId = officerId,
            ActorName = officerName,
            ActorRole = UserRole.DepartmentOfficer,
            FromStatus = previousStatus,
            ToStatus = ComplaintStatus.InProgress,
            Reason = safePublicMessage,
            PublicSummary = safePublicMessage,
            InternalNotes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim(),
            TimestampUtc = now
        };

        try
        {
            await _context.ComplaintActions.InsertOneAsync(action);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to insert timeline action for {PublicId} acknowledgment. Rolling back complaint state.", complaint.PublicComplaintId);
            var rollback = Builders<Complaint>.Update
                .Set(c => c.Status, previousStatus)
                .Set(c => c.AcknowledgedAtUtc, previousAcknowledgedAt)
                .Set(c => c.AckSlaMet, previousAckMet)
                .Set(c => c.SlaPeriods, previousSlaPeriods)
                .Set(c => c.UpdatedAtUtc, previousUpdatedAt);

            await _context.Complaints.UpdateOneAsync(
                c => c.Id == complaint.Id && c.Status == ComplaintStatus.InProgress && c.UpdatedAtUtc == now,
                rollback);
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording the action history. Acknowledgment was rolled back.");
        }

        complaint.Status = ComplaintStatus.InProgress;
        complaint.AcknowledgedAtUtc = now;
        complaint.AckSlaMet = effectiveAckMet;
        complaint.SlaPeriods = updatedPeriods;
        complaint.UpdatedAtUtc = now;

        _dictionaryCache?.Invalidate(complaint.PublicComplaintId);

        _logger.LogInformation("Complaint {PublicId} successfully acknowledged from {FromStatus} by Officer {Officer} ({Dept})",
            complaint.PublicComplaintId, previousStatus, officerName, officerDeptId);

        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<WorkflowResult<Complaint>> AddProgressUpdateAsync(AddProgressUpdateInput input, ClaimsPrincipal officerUser)
    {
        if (!officerUser.IsInRole(UserRole.DepartmentOfficer.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only Department Officers are permitted to add progress updates.");
        }

        var officerDeptId = officerUser.FindFirstValue("DepartmentId");
        if (string.IsNullOrEmpty(officerDeptId))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Officer is not assigned to any department.");
        }

        if (string.IsNullOrWhiteSpace(input.PublicSummary) || input.PublicSummary.Trim().Length < 5)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: A meaningful public progress update of at least 5 characters is required.");
        }

        Complaint? complaint = await FindComplaintSafelyAsync(input.ComplaintId);
        if (complaint == null)
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        if (complaint.AssignedDepartmentId != officerDeptId)
        {
            _logger.LogWarning("Cross-department progress update rejected: Officer from dept {OfficerDept} attempted to update complaint {PublicId} assigned to {AssignedDept}.",
                officerDeptId, complaint.PublicComplaintId, complaint.AssignedDepartmentId);
            return WorkflowResult<Complaint>.Fail("Unauthorized: This complaint is assigned to another department.");
        }

        if (complaint.Status != ComplaintStatus.InProgress)
        {
            _logger.LogWarning("Invalid progress update transition: Complaint {PublicId} is in status {Status}, not InProgress.",
                complaint.PublicComplaintId, complaint.Status);
            return WorkflowResult<Complaint>.Fail($"Invalid workflow action: Progress updates can only be added to complaints currently 'InProgress'. Current status: '{complaint.Status}'.");
        }

        var now = UtcNow();
        var previousUpdatedAt = complaint.UpdatedAtUtc;

        var updateResult = await _context.Complaints.UpdateOneAsync(
            c => c.Id == complaint.Id && c.AssignedDepartmentId == officerDeptId && c.Status == ComplaintStatus.InProgress,
            Builders<Complaint>.Update.Set(c => c.UpdatedAtUtc, now)
        );

        if (updateResult.ModifiedCount == 0)
        {
            _logger.LogWarning("Atomic progress update CAS failed: Complaint {PublicId} status or department changed concurrently.", complaint.PublicComplaintId);
            return WorkflowResult<Complaint>.Fail("Progress update failed: Complaint status has changed or was modified concurrently.");
        }

        var officerId = officerUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var officerName = officerUser.Identity?.Name ?? "Department Officer";

        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Progress Update",
            ActorId = officerId,
            ActorName = officerName,
            ActorRole = UserRole.DepartmentOfficer,
            FromStatus = ComplaintStatus.InProgress,
            ToStatus = ComplaintStatus.InProgress,
            Reason = input.PublicSummary.Trim(),
            PublicSummary = input.PublicSummary.Trim(),
            InternalNotes = string.IsNullOrWhiteSpace(input.InternalNotes) ? null : input.InternalNotes.Trim(),
            TimestampUtc = now
        };

        try
        {
            await _context.ComplaintActions.InsertOneAsync(action);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to insert progress update timeline action for {PublicId}. Rolling back UpdatedAtUtc.", complaint.PublicComplaintId);
            await _context.Complaints.UpdateOneAsync(
                c => c.Id == complaint.Id
                     && c.AssignedDepartmentId == officerDeptId
                     && c.Status == ComplaintStatus.InProgress
                     && c.UpdatedAtUtc == now,
                Builders<Complaint>.Update.Set(c => c.UpdatedAtUtc, previousUpdatedAt)
            );
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording the progress update. Update was rolled back.");
        }

        var postCheck = await _context.Complaints
            .Find(c => c.Id == complaint.Id)
            .Project(c => new { c.Status, c.AssignedDepartmentId })
            .FirstOrDefaultAsync();

        if (postCheck == null || postCheck.Status != ComplaintStatus.InProgress || postCheck.AssignedDepartmentId != officerDeptId)
        {
            _logger.LogWarning(
                "Concurrent state change detected after progress action insert on {PublicId} (Current Status={Status}, Dept={Dept}). Compensating action {ActionId}.",
                complaint.PublicComplaintId, postCheck?.Status, postCheck?.AssignedDepartmentId, action.Id);

            await _context.ComplaintActions.DeleteOneAsync(a => a.Id == action.Id);
            return WorkflowResult<Complaint>.Fail("Progress update failed: Complaint status or department assignment changed concurrently.");
        }

        _dictionaryCache?.Invalidate(complaint.PublicComplaintId);

        complaint.UpdatedAtUtc = now;
        _logger.LogInformation("Progress update added to complaint {PublicId} by Officer {Officer}", complaint.PublicComplaintId, officerName);
        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<WorkflowResult<Complaint>> TransferComplaintAsync(TransferComplaintInput input, ClaimsPrincipal officerUser)
    {
        if (!officerUser.IsInRole(UserRole.DepartmentOfficer.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only Department Officers are permitted to transfer assigned complaints.");
        }

        var officerDeptId = officerUser.FindFirstValue("DepartmentId");
        if (string.IsNullOrEmpty(officerDeptId))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Officer is not assigned to any department.");
        }

        if (string.IsNullOrWhiteSpace(input.ComplaintId))
        {
            return WorkflowResult<Complaint>.Fail("Complaint identifier is required.");
        }

        var trimmedReason = input.TransferReason?.Trim() ?? string.Empty;
        if (trimmedReason.Length < 10)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: A mandatory transfer justification reason of at least 10 characters is required.");
        }
        if (trimmedReason.Length > 1000)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: Transfer justification reason cannot exceed 1000 characters.");
        }

        if (!string.IsNullOrWhiteSpace(input.InternalHandoffNotes) && input.InternalHandoffNotes.Trim().Length > 2000)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: Internal handoff notes cannot exceed 2000 characters.");
        }

        Complaint? complaint = await FindComplaintSafelyAsync(input.ComplaintId);
        if (complaint == null)
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        if (complaint.AssignedDepartmentId != officerDeptId)
        {
            _logger.LogWarning(
                "Cross-department transfer rejected: Officer from dept {OfficerDept} attempted to transfer complaint {PublicId} assigned to {AssignedDept}.",
                officerDeptId, complaint.PublicComplaintId, complaint.AssignedDepartmentId);
            return WorkflowResult<Complaint>.Fail("Unauthorized: This complaint is assigned to another department.");
        }

        if (complaint.Status == ComplaintStatus.Transferred)
        {
            _logger.LogWarning(
                "Repeated transfer rejected before acknowledgment: Complaint {PublicId} is currently Transferred.",
                complaint.PublicComplaintId);
            return WorkflowResult<Complaint>.Fail(
                $"Invalid workflow action: Complaint {complaint.PublicComplaintId} is currently in 'Transferred' status and must be acknowledged by the destination department before another transfer can occur.");
        }

        if (complaint.Status != ComplaintStatus.VerifiedAssigned && complaint.Status != ComplaintStatus.InProgress)
        {
            _logger.LogWarning(
                "Invalid transfer transition rejected: Complaint {PublicId} is in status {Status}.",
                complaint.PublicComplaintId, complaint.Status);
            return WorkflowResult<Complaint>.Fail(
                $"Invalid workflow action: Only complaints in 'VerifiedAssigned' or 'InProgress' status can be transferred. Current status: '{complaint.Status}'.");
        }

        if (string.IsNullOrWhiteSpace(input.DestinationDepartmentId) || !ObjectId.TryParse(input.DestinationDepartmentId, out _))
        {
            return WorkflowResult<Complaint>.Fail("Selected destination department is invalid or currently inactive.");
        }

        var targetDepartment = await _context.Departments
            .Find(d => d.Id == input.DestinationDepartmentId && d.IsActive)
            .FirstOrDefaultAsync();

        if (targetDepartment == null)
        {
            return WorkflowResult<Complaint>.Fail("Selected destination department is invalid or currently inactive.");
        }

        if (targetDepartment.Id == complaint.AssignedDepartmentId)
        {
            return WorkflowResult<Complaint>.Fail("Invalid transfer: Destination department cannot be the same as the currently assigned department.");
        }

        var previousStatus = complaint.Status;
        var previousAssignedDeptId = complaint.AssignedDepartmentId;
        var previousAssignedDeptName = complaint.AssignedDepartmentName;
        var previousPrevDeptId = complaint.PreviousDepartmentId;
        var previousPrevDeptName = complaint.PreviousDepartmentName;
        var previousTransferCount = complaint.TransferCount;
        var previousTransferredAt = complaint.TransferredAtUtc;
        var previousAcknowledgedAt = complaint.AcknowledgedAtUtc;
        var previousAckStart = complaint.AckSlaStartedAtUtc;
        var previousAckDeadline = complaint.AckDeadlineUtc;
        var previousAckMet = complaint.AckSlaMet;
        var previousSlaPeriods = complaint.SlaPeriods;
        var previousUpdatedAt = complaint.UpdatedAtUtc;
        var now = UtcNow();

        var policy = await _slaService.GetActivePolicyAsync();
        var priority = complaint.OfficialPriority ?? PriorityLevel.Normal;
        var (updatedPeriods, newAckDeadline) = _slaService.ApplyTransferAcknowledgmentReset(
            complaint.SlaPeriods,
            targetDepartment.Id,
            targetDepartment.Name,
            priority,
            policy,
            now);

        var update = Builders<Complaint>.Update
            .Set(c => c.Status, ComplaintStatus.Transferred)
            .Set(c => c.AssignedDepartmentId, targetDepartment.Id)
            .Set(c => c.AssignedDepartmentName, targetDepartment.Name)
            .Set(c => c.PreviousDepartmentId, previousAssignedDeptId)
            .Set(c => c.PreviousDepartmentName, previousAssignedDeptName)
            .Set(c => c.TransferCount, previousTransferCount + 1)
            .Set(c => c.TransferredAtUtc, now)
            .Set(c => c.AcknowledgedAtUtc, (DateTime?)null)
            .Set(c => c.AckSlaStartedAtUtc, now)
            .Set(c => c.AckDeadlineUtc, newAckDeadline)
            .Set(c => c.AckSlaMet, (bool?)null)
            .Set(c => c.SlaPeriods, updatedPeriods)
            .Set(c => c.UpdatedAtUtc, now);

        var updateResult = await _context.Complaints.UpdateOneAsync(
            c => c.Id == complaint.Id
                 && c.AssignedDepartmentId == officerDeptId
                 && (c.Status == ComplaintStatus.VerifiedAssigned || c.Status == ComplaintStatus.InProgress),
            update
        );

        if (updateResult.ModifiedCount == 0)
        {
            _logger.LogWarning(
                "Atomic transfer failed: Complaint {PublicId} status or department ownership changed concurrently.",
                complaint.PublicComplaintId);
            return WorkflowResult<Complaint>.Fail("Transfer failed: Complaint status or department assignment has changed concurrently.");
        }

        var officerId = officerUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var officerName = officerUser.Identity?.Name ?? "Department Officer";
        var sourceDeptDisplay = previousAssignedDeptName ?? "Previous Department";
        var publicSummary = $"Complaint transferred from {sourceDeptDisplay} to {targetDepartment.Name}.";

        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Department Transfer",
            ActorId = officerId,
            ActorName = officerName,
            ActorRole = UserRole.DepartmentOfficer,
            FromStatus = previousStatus,
            ToStatus = ComplaintStatus.Transferred,
            Reason = trimmedReason,
            PublicSummary = publicSummary,
            InternalNotes = string.IsNullOrWhiteSpace(input.InternalHandoffNotes) ? null : input.InternalHandoffNotes.Trim(),
            FromDepartmentId = previousAssignedDeptId,
            FromDepartmentName = previousAssignedDeptName,
            ToDepartmentId = targetDepartment.Id,
            ToDepartmentName = targetDepartment.Name,
            PreviousAcknowledgedAtUtc = previousAcknowledgedAt,
            TimestampUtc = now
        };

        try
        {
            await _context.ComplaintActions.InsertOneAsync(action);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to insert timeline action for {PublicId}. Rolling back complaint state.",
                complaint.PublicComplaintId);

            var rollback = Builders<Complaint>.Update
                .Set(c => c.Status, previousStatus)
                .Set(c => c.AssignedDepartmentId, previousAssignedDeptId)
                .Set(c => c.AssignedDepartmentName, previousAssignedDeptName)
                .Set(c => c.PreviousDepartmentId, previousPrevDeptId)
                .Set(c => c.PreviousDepartmentName, previousPrevDeptName)
                .Set(c => c.TransferCount, previousTransferCount)
                .Set(c => c.TransferredAtUtc, previousTransferredAt)
                .Set(c => c.AcknowledgedAtUtc, previousAcknowledgedAt)
                .Set(c => c.AckSlaStartedAtUtc, previousAckStart)
                .Set(c => c.AckDeadlineUtc, previousAckDeadline)
                .Set(c => c.AckSlaMet, previousAckMet)
                .Set(c => c.SlaPeriods, previousSlaPeriods)
                .Set(c => c.UpdatedAtUtc, previousUpdatedAt);

            await _context.Complaints.UpdateOneAsync(
                c => c.Id == complaint.Id && c.Status == ComplaintStatus.Transferred && c.UpdatedAtUtc == now,
                rollback);
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording the transfer history. Transfer was rolled back.");
        }

        complaint.Status = ComplaintStatus.Transferred;
        complaint.AssignedDepartmentId = targetDepartment.Id;
        complaint.AssignedDepartmentName = targetDepartment.Name;
        complaint.PreviousDepartmentId = previousAssignedDeptId;
        complaint.PreviousDepartmentName = previousAssignedDeptName;
        complaint.TransferCount = previousTransferCount + 1;
        complaint.TransferredAtUtc = now;
        complaint.AcknowledgedAtUtc = null;
        complaint.AckSlaStartedAtUtc = now;
        complaint.AckDeadlineUtc = newAckDeadline;
        complaint.AckSlaMet = null;
        complaint.SlaPeriods = updatedPeriods;
        complaint.UpdatedAtUtc = now;

        _dictionaryCache?.Invalidate(complaint.PublicComplaintId);

        if (_notificationService != null)
        {
            try
            {
                await _notificationService.CreateTransferNotificationsAsync(
                    complaint,
                    sourceDeptDisplay,
                    targetDepartment.Id,
                    targetDepartment.Name);
            }
            catch (Exception notifEx)
            {
                _logger.LogError(notifEx,
                    "Transfer succeeded for {PublicId}, but creating in-app notifications failed.",
                    complaint.PublicComplaintId);
            }
        }

        _logger.LogInformation(
            "Complaint {PublicId} transferred by Officer {Officer} from {FromDept} to {ToDept} (Transfer #{Count}).",
            complaint.PublicComplaintId, officerName, sourceDeptDisplay, targetDepartment.Name, complaint.TransferCount);

        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<WorkflowResult<Complaint>> RejectTransferAsync(RejectTransferInput input, ClaimsPrincipal officerUser)
    {
        if (!officerUser.IsInRole(UserRole.DepartmentOfficer.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only Department Officers are permitted to return misrouted transfers.");
        }

        var officerDeptId = officerUser.FindFirstValue("DepartmentId");
        var officerDeptName = officerUser.FindFirstValue("DepartmentName") ?? "Department";
        if (string.IsNullOrEmpty(officerDeptId))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Officer is not assigned to any department.");
        }

        if (string.IsNullOrWhiteSpace(input.ComplaintId))
        {
            return WorkflowResult<Complaint>.Fail("Complaint identifier is required.");
        }

        var trimmedReason = input.RejectionReason?.Trim() ?? string.Empty;
        if (trimmedReason.Length < 10)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: A mandatory return justification reason of at least 10 characters is required.");
        }
        if (trimmedReason.Length > 1000)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: Justification reason cannot exceed 1000 characters.");
        }

        Complaint? complaint = await FindComplaintSafelyAsync(input.ComplaintId);
        if (complaint == null)
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        if (complaint.AssignedDepartmentId != officerDeptId)
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: This complaint is not assigned to your department.");
        }

        if (complaint.Status != ComplaintStatus.Transferred)
        {
            return WorkflowResult<Complaint>.Fail($"Invalid workflow action: Only complaints in 'Transferred' status can be returned. Current status is '{complaint.Status}'.");
        }

        if (string.IsNullOrEmpty(complaint.PreviousDepartmentId))
        {
            return WorkflowResult<Complaint>.Fail("Cannot return transfer: Original sending department record is missing.");
        }

        var targetDept = await _context.Departments
            .Find(d => d.Id == complaint.PreviousDepartmentId && d.IsActive)
            .FirstOrDefaultAsync();

        if (targetDept == null)
        {
            return WorkflowResult<Complaint>.Fail("Cannot return transfer: Originating department is no longer active.");
        }

        var now = UtcNow();
        var officerId = officerUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var officerName = officerUser.Identity?.Name ?? "Department Officer";

        var policy = await _slaService.GetActivePolicyAsync();
        var priority = complaint.OfficialPriority ?? PriorityLevel.Normal;
        var (updatedPeriods, newAckDeadline) = _slaService.ApplyTransferAcknowledgmentReset(
            complaint.SlaPeriods,
            targetDept.Id,
            targetDept.Name,
            priority,
            policy,
            now);

        var previousStatus = complaint.Status;
        var previousAssignedDeptId = complaint.AssignedDepartmentId;
        var previousAssignedDeptName = complaint.AssignedDepartmentName;
        var previousPrevDeptId = complaint.PreviousDepartmentId;
        var previousPrevDeptName = complaint.PreviousDepartmentName;
        var previousTransferCount = complaint.TransferCount;
        var previousTransferredAt = complaint.TransferredAtUtc;
        var previousAcknowledgedAt = complaint.AcknowledgedAtUtc;
        var previousAckStart = complaint.AckSlaStartedAtUtc;
        var previousAckDeadline = complaint.AckDeadlineUtc;
        var previousAckMet = complaint.AckSlaMet;
        var previousSlaPeriods = complaint.SlaPeriods;
        var previousUpdatedAt = complaint.UpdatedAtUtc;

        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Transfer Rejected & Returned",
            FromStatus = ComplaintStatus.Transferred,
            ToStatus = ComplaintStatus.Transferred,
            ActorId = officerId,
            ActorName = officerName,
            ActorRole = UserRole.DepartmentOfficer,
            FromDepartmentId = officerDeptId,
            FromDepartmentName = officerDeptName,
            ToDepartmentId = targetDept.Id,
            ToDepartmentName = targetDept.Name,
            Reason = trimmedReason,
            PublicSummary = $"Transfer rejected as misrouted and returned to {targetDept.Name}: {trimmedReason}",
            InternalNotes = string.IsNullOrWhiteSpace(input.InternalNotes) ? null : input.InternalNotes.Trim(),
            TimestampUtc = now
        };

        var updateFilter = Builders<Complaint>.Filter.And(
            Builders<Complaint>.Filter.Eq(c => c.Id, complaint.Id),
            Builders<Complaint>.Filter.Eq(c => c.Status, ComplaintStatus.Transferred),
            Builders<Complaint>.Filter.Eq(c => c.AssignedDepartmentId, officerDeptId)
        );

        var updateDefinition = Builders<Complaint>.Update
            .Set(c => c.AssignedDepartmentId, targetDept.Id)
            .Set(c => c.AssignedDepartmentName, targetDept.Name)
            .Set(c => c.PreviousDepartmentId, officerDeptId)
            .Set(c => c.PreviousDepartmentName, officerDeptName)
            .Set(c => c.TransferredAtUtc, now)
            .Set(c => c.AcknowledgedAtUtc, (DateTime?)null)
            .Set(c => c.AckSlaStartedAtUtc, now)
            .Set(c => c.AckDeadlineUtc, newAckDeadline)
            .Set(c => c.AckSlaMet, (bool?)null)
            .Set(c => c.SlaPeriods, updatedPeriods)
            .Inc(c => c.TransferCount, 1)
            .Set(c => c.UpdatedAtUtc, now);

        var updateResult = await _context.Complaints.UpdateOneAsync(updateFilter, updateDefinition);
        if (updateResult.ModifiedCount == 0)
        {
            return WorkflowResult<Complaint>.Fail("Concurrency conflict: Complaint was already updated or acknowledged by another process.");
        }

        try
        {
            await _context.ComplaintActions.InsertOneAsync(action);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to insert transfer return action for {PublicId}. Rolling back.", complaint.PublicComplaintId);
            var rollback = Builders<Complaint>.Update
                .Set(c => c.Status, previousStatus)
                .Set(c => c.AssignedDepartmentId, previousAssignedDeptId)
                .Set(c => c.AssignedDepartmentName, previousAssignedDeptName)
                .Set(c => c.PreviousDepartmentId, previousPrevDeptId)
                .Set(c => c.PreviousDepartmentName, previousPrevDeptName)
                .Set(c => c.TransferCount, previousTransferCount)
                .Set(c => c.TransferredAtUtc, previousTransferredAt)
                .Set(c => c.AcknowledgedAtUtc, previousAcknowledgedAt)
                .Set(c => c.AckSlaStartedAtUtc, previousAckStart)
                .Set(c => c.AckDeadlineUtc, previousAckDeadline)
                .Set(c => c.AckSlaMet, previousAckMet)
                .Set(c => c.SlaPeriods, previousSlaPeriods)
                .Set(c => c.UpdatedAtUtc, previousUpdatedAt);

            await _context.Complaints.UpdateOneAsync(c => c.Id == complaint.Id && c.UpdatedAtUtc == now, rollback);
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording the transfer return. Action was rolled back.");
        }

        _dictionaryCache?.Invalidate(complaint.PublicComplaintId);

        if (_notificationService != null)
        {
            try
            {
                await _notificationService.CreateTransferNotificationsAsync(
                    complaint,
                    officerDeptName,
                    targetDept.Id,
                    targetDept.Name);
            }
            catch (Exception notifEx)
            {
                _logger.LogError(notifEx,
                    "Transfer return succeeded for {PublicId}, but creating in-app notifications failed.",
                    complaint.PublicComplaintId);
            }
        }

        complaint.AssignedDepartmentId = targetDept.Id;
        complaint.AssignedDepartmentName = targetDept.Name;
        complaint.PreviousDepartmentId = officerDeptId;
        complaint.PreviousDepartmentName = officerDeptName;
        complaint.TransferCount = previousTransferCount + 1;
        complaint.TransferredAtUtc = now;
        complaint.AcknowledgedAtUtc = null;
        complaint.AckSlaStartedAtUtc = now;
        complaint.AckDeadlineUtc = newAckDeadline;
        complaint.AckSlaMet = null;
        complaint.SlaPeriods = updatedPeriods;
        complaint.UpdatedAtUtc = now;

        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<WorkflowResult<Complaint>> SubmitResolutionAsync(SubmitResolutionInput input, ClaimsPrincipal officerUser)
    {
        if (!officerUser.IsInRole(UserRole.DepartmentOfficer.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only Department Officers may submit complaint resolutions.");
        }

        var officerDeptId = officerUser.FindFirstValue("DepartmentId");
        if (string.IsNullOrEmpty(officerDeptId))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Officer is not assigned to any department.");
        }

        var summary = input.ResolutionSummary?.Trim() ?? string.Empty;
        if (summary.Length < 10)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: A meaningful resolution summary of at least 10 characters is required.");
        }
        if (summary.Length > 2000)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: Resolution summary cannot exceed 2000 characters.");
        }

        if (!string.IsNullOrWhiteSpace(input.InternalNotes) && input.InternalNotes.Trim().Length > 2000)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: Internal notes cannot exceed 2000 characters.");
        }

        var complaint = await FindComplaintSafelyAsync(input.ComplaintId);
        if (complaint == null)
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        if (complaint.AssignedDepartmentId != officerDeptId)
        {
            _logger.LogWarning("Cross-department resolution rejected: Officer {Dept} attempted resolution on {PublicId} owned by {OwnerDept}.",
                officerDeptId, complaint.PublicComplaintId, complaint.AssignedDepartmentId);
            return WorkflowResult<Complaint>.Fail("Unauthorized: This complaint is assigned to another department.");
        }

        if (complaint.Status == ComplaintStatus.AwaitingCitizenReview)
        {
            return WorkflowResult<Complaint>.Fail($"Resolution has already been submitted for complaint {complaint.PublicComplaintId} and is awaiting citizen review.");
        }

        if (complaint.Status == ComplaintStatus.Reopened)
        {
            return WorkflowResult<Complaint>.Fail("Invalid workflow action: Reopened complaints must be acknowledged by your department before submitting a new resolution.");
        }

        if (complaint.Status != ComplaintStatus.InProgress)
        {
            return WorkflowResult<Complaint>.Fail($"Invalid workflow action: Resolution can only be submitted when status is 'InProgress'. Current status: '{complaint.Status}'.");
        }

        if (_evidenceService == null)
        {
            return WorkflowResult<Complaint>.Fail("System error: Evidence validation service is unavailable.");
        }

        var evidenceCheck = await _evidenceService.ValidateResolutionEvidenceExistsAsync(
            complaint.Id,
            officerDeptId,
            complaint.ReopenedAtUtc);

        if (!evidenceCheck.HasValidResolutionEvidence)
        {
            return WorkflowResult<Complaint>.Fail(
                evidenceCheck.ErrorMessage ?? "Resolution evidence is mandatory before submitting a claimed resolution.");
        }

        var now = UtcNow();
        var deadline = now.AddDays(CitizenReviewWindowDays);
        var officerId = officerUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var officerName = officerUser.Identity?.Name ?? "Department Officer";

        var prevStatus = complaint.Status;
        var prevResSummary = complaint.ResolutionSummary;
        var prevResById = complaint.ResolvedByUserId;
        var prevResByName = complaint.ResolvedByName;
        var prevResAt = complaint.ResolutionSubmittedAtUtc;
        var prevDeadline = complaint.ReviewDeadlineUtc;
        var prevResStopped = complaint.ResolutionSlaStoppedAtUtc;
        var prevResMet = complaint.ResolutionSlaMet;
        var prevSlaPeriods = complaint.SlaPeriods;
        var prevUpdatedAt = complaint.UpdatedAtUtc;

        var (updatedPeriods, resMet) = _slaService.CloseActiveResolutionPeriod(complaint.SlaPeriods, now);
        bool? effectiveResMet = complaint.ResolutionSlaDeadlineUtc.HasValue ? resMet : prevResMet;

        var update = Builders<Complaint>.Update
            .Set(c => c.Status, ComplaintStatus.AwaitingCitizenReview)
            .Set(c => c.ResolutionSummary, summary)
            .Set(c => c.ResolvedByUserId, officerId)
            .Set(c => c.ResolvedByName, officerName)
            .Set(c => c.ResolutionSubmittedAtUtc, now)
            .Set(c => c.ReviewDeadlineUtc, deadline)
            .Set(c => c.ResolutionSlaStoppedAtUtc, now)
            .Set(c => c.ResolutionSlaMet, effectiveResMet)
            .Set(c => c.SlaPeriods, updatedPeriods)
            .Set(c => c.UpdatedAtUtc, now);

        var updateResult = await _context.Complaints.UpdateOneAsync(
            c => c.Id == complaint.Id
                 && c.AssignedDepartmentId == officerDeptId
                 && c.Status == ComplaintStatus.InProgress,
            update);

        if (updateResult.ModifiedCount == 0)
        {
            return WorkflowResult<Complaint>.Fail("Resolution submission failed: Complaint status or ownership changed concurrently.");
        }

        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Resolution Submitted",
            ActorId = officerId,
            ActorName = officerName,
            ActorRole = UserRole.DepartmentOfficer,
            FromStatus = prevStatus,
            ToStatus = ComplaintStatus.AwaitingCitizenReview,
            Reason = summary,
            PublicSummary = $"Department submitted resolution claim. 7-day citizen review open until {deadline:yyyy-MM-dd HH:mm} UTC.",
            InternalNotes = string.IsNullOrWhiteSpace(input.InternalNotes) ? null : input.InternalNotes.Trim(),
            TimestampUtc = now
        };

        try
        {
            await _context.ComplaintActions.InsertOneAsync(action);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to insert resolution timeline action for {PublicId}. Rolling back.", complaint.PublicComplaintId);
            var rollback = Builders<Complaint>.Update
                .Set(c => c.Status, prevStatus)
                .Set(c => c.ResolutionSummary, prevResSummary)
                .Set(c => c.ResolvedByUserId, prevResById)
                .Set(c => c.ResolvedByName, prevResByName)
                .Set(c => c.ResolutionSubmittedAtUtc, prevResAt)
                .Set(c => c.ReviewDeadlineUtc, prevDeadline)
                .Set(c => c.ResolutionSlaStoppedAtUtc, prevResStopped)
                .Set(c => c.ResolutionSlaMet, prevResMet)
                .Set(c => c.SlaPeriods, prevSlaPeriods)
                .Set(c => c.UpdatedAtUtc, prevUpdatedAt);

            await _context.Complaints.UpdateOneAsync(
                c => c.Id == complaint.Id && c.Status == ComplaintStatus.AwaitingCitizenReview && c.UpdatedAtUtc == now,
                rollback);
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording resolution history. Submission was rolled back.");
        }

        complaint.Status = ComplaintStatus.AwaitingCitizenReview;
        complaint.ResolutionSummary = summary;
        complaint.ResolvedByUserId = officerId;
        complaint.ResolvedByName = officerName;
        complaint.ResolutionSubmittedAtUtc = now;
        complaint.ReviewDeadlineUtc = deadline;
        complaint.ResolutionSlaStoppedAtUtc = now;
        complaint.ResolutionSlaMet = effectiveResMet;
        complaint.SlaPeriods = updatedPeriods;
        complaint.UpdatedAtUtc = now;

        _dictionaryCache?.Invalidate(complaint.PublicComplaintId);

        if (_notificationService != null)
        {
            try
            {
                await _notificationService.CreateResolutionSubmittedNotificationAsync(complaint);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Resolution submitted for {PublicId}, but notification failed.", complaint.PublicComplaintId);
            }
        }

        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<WorkflowResult<Complaint>> AcceptResolutionAsync(AcceptResolutionInput input, ClaimsPrincipal citizenUser)
    {
        if (!citizenUser.IsInRole(UserRole.Citizen.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only citizens may accept a complaint resolution.");
        }

        var citizenId = citizenUser.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(citizenId))
        {
            return WorkflowResult<Complaint>.Fail("Authentication error: Citizen identifier could not be verified.");
        }

        if (!string.IsNullOrWhiteSpace(input.Note) && input.Note.Trim().Length > 1000)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: Acceptance note cannot exceed 1000 characters.");
        }

        var complaint = await FindComplaintSafelyAsync(input.ComplaintId);
        if (complaint == null)
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        if (complaint.CitizenId != citizenId)
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: You can only review resolutions for your own complaints.");
        }

        if (complaint.Status != ComplaintStatus.AwaitingCitizenReview)
        {
            return WorkflowResult<Complaint>.Fail($"Invalid workflow action: Resolution can only be accepted while status is 'AwaitingCitizenReview'. Current status: '{complaint.Status}'.");
        }

        var now = UtcNow();
        var prevStatus = complaint.Status;
        var prevClosedAt = complaint.ClosedAtUtc;
        var prevClosureReason = complaint.ClosureReason;
        var prevUpdatedAt = complaint.UpdatedAtUtc;
        var closureReason = "Resolution confirmed and accepted by citizen.";

        var update = Builders<Complaint>.Update
            .Set(c => c.Status, ComplaintStatus.ResolvedCitizenConfirmed)
            .Set(c => c.ClosedAtUtc, now)
            .Set(c => c.ClosureReason, closureReason)
            .Set(c => c.UpdatedAtUtc, now);

        var updateResult = await _context.Complaints.UpdateOneAsync(
            c => c.Id == complaint.Id
                 && c.CitizenId == citizenId
                 && c.Status == ComplaintStatus.AwaitingCitizenReview,
            update);

        if (updateResult.ModifiedCount == 0)
        {
            return WorkflowResult<Complaint>.Fail("Acceptance failed: Complaint status has changed or was already decided concurrently.");
        }

        var cleanNote = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        var citizenName = citizenUser.Identity?.Name ?? "Citizen";
        var publicSummary = "Citizen accepted and confirmed the department resolution. Complaint closed.";

        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Resolution Accepted",
            ActorId = citizenId,
            ActorName = citizenName,
            ActorRole = UserRole.Citizen,
            FromStatus = prevStatus,
            ToStatus = ComplaintStatus.ResolvedCitizenConfirmed,
            Reason = cleanNote ?? publicSummary,
            PublicSummary = publicSummary,
            TimestampUtc = now
        };

        try
        {
            await _context.ComplaintActions.InsertOneAsync(action);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to insert acceptance timeline action for {PublicId}. Rolling back.", complaint.PublicComplaintId);
            var rollback = Builders<Complaint>.Update
                .Set(c => c.Status, prevStatus)
                .Set(c => c.ClosedAtUtc, prevClosedAt)
                .Set(c => c.ClosureReason, prevClosureReason)
                .Set(c => c.UpdatedAtUtc, prevUpdatedAt);

            await _context.Complaints.UpdateOneAsync(c => c.Id == complaint.Id, rollback);
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording your acceptance. Action was rolled back.");
        }

        complaint.Status = ComplaintStatus.ResolvedCitizenConfirmed;
        complaint.ClosedAtUtc = now;
        complaint.ClosureReason = closureReason;
        complaint.UpdatedAtUtc = now;

        _dictionaryCache?.Invalidate(complaint.PublicComplaintId);

        if (_notificationService != null)
        {
            try
            {
                await _notificationService.CreateResolutionAcceptedNotificationAsync(complaint);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Acceptance succeeded for {PublicId}, but notification failed.", complaint.PublicComplaintId);
            }
        }

        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<WorkflowResult<Complaint>> DisputeResolutionAsync(DisputeResolutionInput input, ClaimsPrincipal citizenUser)
    {
        if (!citizenUser.IsInRole(UserRole.Citizen.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only citizens may dispute a complaint resolution.");
        }

        var citizenId = citizenUser.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(citizenId))
        {
            return WorkflowResult<Complaint>.Fail("Authentication error: Citizen identifier could not be verified.");
        }

        var reason = input.DisputeReason?.Trim() ?? string.Empty;
        if (reason.Length < 10)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: A mandatory dispute reason of at least 10 characters is required.");
        }
        if (reason.Length > 1500)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: Dispute reason cannot exceed 1500 characters.");
        }

        var complaint = await FindComplaintSafelyAsync(input.ComplaintId);
        if (complaint == null)
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        if (complaint.CitizenId != citizenId)
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: You can only dispute resolutions for your own complaints.");
        }

        if (complaint.Status != ComplaintStatus.AwaitingCitizenReview)
        {
            return WorkflowResult<Complaint>.Fail($"Invalid workflow action: Resolution can only be disputed while status is 'AwaitingCitizenReview'. Current status: '{complaint.Status}'.");
        }

        var now = UtcNow();
        var prevStatus = complaint.Status;
        var prevDisputeReason = complaint.DisputeReason;
        var prevDisputedAt = complaint.DisputedAtUtc;
        var prevUpdatedAt = complaint.UpdatedAtUtc;

        var update = Builders<Complaint>.Update
            .Set(c => c.Status, ComplaintStatus.Disputed)
            .Set(c => c.DisputeReason, reason)
            .Set(c => c.DisputedAtUtc, now)
            .Set(c => c.UpdatedAtUtc, now);

        var updateResult = await _context.Complaints.UpdateOneAsync(
            c => c.Id == complaint.Id
                 && c.CitizenId == citizenId
                 && c.Status == ComplaintStatus.AwaitingCitizenReview,
            update);

        if (updateResult.ModifiedCount == 0)
        {
            return WorkflowResult<Complaint>.Fail("Dispute failed: Complaint status has changed or was already decided concurrently.");
        }

        var citizenName = citizenUser.Identity?.Name ?? "Citizen";
        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Resolution Disputed",
            ActorId = citizenId,
            ActorName = citizenName,
            ActorRole = UserRole.Citizen,
            FromStatus = prevStatus,
            ToStatus = ComplaintStatus.Disputed,
            Reason = reason,
            PublicSummary = "Citizen disputed the department resolution. Escalated to Supervisor review.",
            TimestampUtc = now
        };

        try
        {
            await _context.ComplaintActions.InsertOneAsync(action);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to insert dispute timeline action for {PublicId}. Rolling back.", complaint.PublicComplaintId);
            var rollback = Builders<Complaint>.Update
                .Set(c => c.Status, prevStatus)
                .Set(c => c.DisputeReason, prevDisputeReason)
                .Set(c => c.DisputedAtUtc, prevDisputedAt)
                .Set(c => c.UpdatedAtUtc, prevUpdatedAt);

            await _context.Complaints.UpdateOneAsync(c => c.Id == complaint.Id, rollback);
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording your dispute. Action was rolled back.");
        }

        complaint.Status = ComplaintStatus.Disputed;
        complaint.DisputeReason = reason;
        complaint.DisputedAtUtc = now;
        complaint.UpdatedAtUtc = now;

        _dictionaryCache?.Invalidate(complaint.PublicComplaintId);

        if (_notificationService != null)
        {
            try
            {
                await _notificationService.CreateDisputeNotificationsAsync(complaint);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dispute succeeded for {PublicId}, but notification failed.", complaint.PublicComplaintId);
            }
        }

        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<int> ProcessExpiredReviewsAsync(CancellationToken cancellationToken = default)
    {
        var now = UtcNow();

        var expiredCandidates = await _context.Complaints
            .Find(c => c.Status == ComplaintStatus.AwaitingCitizenReview
                       && c.ReviewDeadlineUtc != null
                       && c.ReviewDeadlineUtc <= now)
            .ToListAsync(cancellationToken);

        var closedCount = 0;

        foreach (var candidate in expiredCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            const string closureReason = "Automatically closed after 7-day citizen review period elapsed without response.";
            var prevUpdatedAt = candidate.UpdatedAtUtc;
            var prevClosedAt = candidate.ClosedAtUtc;
            var prevClosureReason = candidate.ClosureReason;

            var update = Builders<Complaint>.Update
                .Set(c => c.Status, ComplaintStatus.ClosedNoCitizenResponse)
                .Set(c => c.ClosedAtUtc, now)
                .Set(c => c.ClosureReason, closureReason)
                .Set(c => c.UpdatedAtUtc, now);

            var result = await _context.Complaints.UpdateOneAsync(
                c => c.Id == candidate.Id
                     && c.Status == ComplaintStatus.AwaitingCitizenReview
                     && c.ReviewDeadlineUtc != null
                     && c.ReviewDeadlineUtc <= now,
                update,
                cancellationToken: cancellationToken);

            if (result.ModifiedCount == 0)
            {
                continue;
            }

            var action = new ComplaintAction
            {
                Id = ObjectId.GenerateNewId().ToString(),
                ComplaintId = candidate.Id,
                PublicComplaintId = candidate.PublicComplaintId,
                ActionType = "Auto-Closed (No Citizen Response)",
                ActorId = "system-deadline-processor",
                ActorName = "System (7-Day Review Expiry)",
                ActorRole = UserRole.Administrator,
                FromStatus = ComplaintStatus.AwaitingCitizenReview,
                ToStatus = ComplaintStatus.ClosedNoCitizenResponse,
                Reason = closureReason,
                PublicSummary = closureReason,
                TimestampUtc = now
            };

            try
            {
                await _context.ComplaintActions.InsertOneAsync(action, cancellationToken: cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to insert auto-closure timeline action for {PublicId}. Rolling back.", candidate.PublicComplaintId);
                var rollback = Builders<Complaint>.Update
                    .Set(c => c.Status, ComplaintStatus.AwaitingCitizenReview)
                    .Set(c => c.ClosedAtUtc, prevClosedAt)
                    .Set(c => c.ClosureReason, prevClosureReason)
                    .Set(c => c.UpdatedAtUtc, prevUpdatedAt);

                await _context.Complaints.UpdateOneAsync(c => c.Id == candidate.Id, rollback, cancellationToken: CancellationToken.None);
                continue;
            }

            candidate.Status = ComplaintStatus.ClosedNoCitizenResponse;
            candidate.ClosedAtUtc = now;
            candidate.ClosureReason = closureReason;
            candidate.UpdatedAtUtc = now;
            closedCount++;

            _dictionaryCache?.Invalidate(candidate.PublicComplaintId);

            if (_notificationService != null)
            {
                try
                {
                    await _notificationService.CreateNoResponseClosureNotificationsAsync(candidate);
                }
                catch (Exception notifEx)
                {
                    _logger.LogError(notifEx, "Auto-closure succeeded for {PublicId}, but notification failed.", candidate.PublicComplaintId);
                }
            }
        }

        return closedCount;
    }

    public async Task<WorkflowResult<Complaint>> ReviewDisputeAsync(ReviewDisputeInput input, ClaimsPrincipal supervisorUser)
    {
        if (!supervisorUser.IsInRole(UserRole.Supervisor.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only Supervisors may review disputed complaints.");
        }

        var supervisorId = supervisorUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var supervisorName = supervisorUser.Identity?.Name ?? "Supervisor";

        var decisionReason = input.DecisionReason?.Trim() ?? string.Empty;
        if (decisionReason.Length < 10)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: A mandatory supervisory decision reason of at least 10 characters is required.");
        }
        if (decisionReason.Length > 1500)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: Decision reason cannot exceed 1500 characters.");
        }

        var complaint = await FindComplaintSafelyAsync(input.ComplaintId);
        if (complaint == null)
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        if (complaint.Status != ComplaintStatus.Disputed)
        {
            return WorkflowResult<Complaint>.Fail($"Invalid workflow action: Only complaints in 'Disputed' status can undergo dispute review. Current status: '{complaint.Status}'.");
        }

        var now = UtcNow();
        var prevStatus = complaint.Status;
        var prevSupReason = complaint.SupervisorDecisionReason;
        var prevSupAt = complaint.SupervisorDecisionAtUtc;
        var prevSupId = complaint.SupervisorActorId;
        var prevSupName = complaint.SupervisorActorName;
        var prevReopenedAt = complaint.ReopenedAtUtc;
        var prevReopenCount = complaint.ReopenCount;
        var prevAckAt = complaint.AcknowledgedAtUtc;
        var prevDeadline = complaint.ReviewDeadlineUtc;
        var prevClosedAt = complaint.ClosedAtUtc;
        var prevClosureReason = complaint.ClosureReason;
        var prevAckStart = complaint.AckSlaStartedAtUtc;
        var prevAckDeadline = complaint.AckDeadlineUtc;
        var prevAckMet = complaint.AckSlaMet;
        var prevResStart = complaint.ResolutionSlaStartedAtUtc;
        var prevResDeadline = complaint.ResolutionSlaDeadlineUtc;
        var prevResStopped = complaint.ResolutionSlaStoppedAtUtc;
        var prevResMet = complaint.ResolutionSlaMet;
        var prevPolicyVer = complaint.SlaPolicyVersion;
        var prevSlaPeriods = complaint.SlaPeriods;
        var prevUpdatedAt = complaint.UpdatedAtUtc;

        var targetStatus = input.ApproveDispute
            ? ComplaintStatus.Reopened
            : ComplaintStatus.ResolvedSupervisorUpheld;

        UpdateDefinition<Complaint> update;
        List<SlaPeriodRecord>? reopenedSlaPeriods = null;
        DateTime? newAckDeadline = null;
        DateTime? newResDeadline = null;
        int? newPolicyVer = null;

        if (input.ApproveDispute)
        {
            var policy = await _slaService.GetActivePolicyAsync();
            var priority = complaint.OfficialPriority ?? PriorityLevel.Normal;
            var reset = _slaService.ApplyReopenSlaReset(
                complaint.SlaPeriods,
                complaint.AssignedDepartmentId,
                complaint.AssignedDepartmentName,
                priority,
                policy,
                now,
                "Dispute Approved (Reopened for Rework)");

            reopenedSlaPeriods = reset.UpdatedPeriods;
            newAckDeadline = reset.NewAckDeadlineUtc;
            newResDeadline = reset.NewResolutionDeadlineUtc;
            newPolicyVer = policy.Version;

            update = Builders<Complaint>.Update
                .Set(c => c.Status, ComplaintStatus.Reopened)
                .Set(c => c.SupervisorDecisionReason, decisionReason)
                .Set(c => c.SupervisorDecisionAtUtc, now)
                .Set(c => c.SupervisorActorId, supervisorId)
                .Set(c => c.SupervisorActorName, supervisorName)
                .Set(c => c.ReopenedAtUtc, now)
                .Set(c => c.ReopenCount, prevReopenCount + 1)
                .Set(c => c.AcknowledgedAtUtc, (DateTime?)null)
                .Set(c => c.ReviewDeadlineUtc, (DateTime?)null)
                .Set(c => c.AckSlaStartedAtUtc, now)
                .Set(c => c.AckDeadlineUtc, newAckDeadline)
                .Set(c => c.AckSlaMet, (bool?)null)
                .Set(c => c.ResolutionSlaStartedAtUtc, now)
                .Set(c => c.ResolutionSlaDeadlineUtc, newResDeadline)
                .Set(c => c.ResolutionSlaStoppedAtUtc, (DateTime?)null)
                .Set(c => c.ResolutionSlaMet, (bool?)null)
                .Set(c => c.SlaPolicyVersion, policy.Version)
                .Set(c => c.SlaPeriods, reopenedSlaPeriods)
                .Set(c => c.UpdatedAtUtc, now);
        }
        else
        {
            update = Builders<Complaint>.Update
                .Set(c => c.Status, ComplaintStatus.ResolvedSupervisorUpheld)
                .Set(c => c.SupervisorDecisionReason, decisionReason)
                .Set(c => c.SupervisorDecisionAtUtc, now)
                .Set(c => c.SupervisorActorId, supervisorId)
                .Set(c => c.SupervisorActorName, supervisorName)
                .Set(c => c.ClosedAtUtc, now)
                .Set(c => c.ClosureReason, "Supervisor upheld department resolution following dispute review.")
                .Set(c => c.UpdatedAtUtc, now);
        }

        var updateResult = await _context.Complaints.UpdateOneAsync(
            c => c.Id == complaint.Id && c.Status == ComplaintStatus.Disputed,
            update);

        if (updateResult.ModifiedCount == 0)
        {
            return WorkflowResult<Complaint>.Fail("Dispute review failed: Complaint status changed or was already decided concurrently.");
        }

        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = input.ApproveDispute
                ? "Dispute Approved (Reopened for Rework)"
                : "Dispute Rejected (Resolution Upheld)",
            ActorId = supervisorId,
            ActorName = supervisorName,
            ActorRole = UserRole.Supervisor,
            FromStatus = prevStatus,
            ToStatus = targetStatus,
            Reason = decisionReason,
            PublicSummary = input.ApproveDispute
                ? $"Supervisor upheld the citizen dispute. Complaint reopened for {complaint.AssignedDepartmentName ?? "department"} rework."
                : "Supervisor rejected the citizen dispute and upheld the department's resolution.",
            TimestampUtc = now
        };

        try
        {
            await _context.ComplaintActions.InsertOneAsync(action);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to insert dispute decision timeline action for {PublicId}. Rolling back.", complaint.PublicComplaintId);
            var rollback = Builders<Complaint>.Update
                .Set(c => c.Status, prevStatus)
                .Set(c => c.SupervisorDecisionReason, prevSupReason)
                .Set(c => c.SupervisorDecisionAtUtc, prevSupAt)
                .Set(c => c.SupervisorActorId, prevSupId)
                .Set(c => c.SupervisorActorName, prevSupName)
                .Set(c => c.ReopenedAtUtc, prevReopenedAt)
                .Set(c => c.ReopenCount, prevReopenCount)
                .Set(c => c.AcknowledgedAtUtc, prevAckAt)
                .Set(c => c.ReviewDeadlineUtc, prevDeadline)
                .Set(c => c.ClosedAtUtc, prevClosedAt)
                .Set(c => c.ClosureReason, prevClosureReason)
                .Set(c => c.AckSlaStartedAtUtc, prevAckStart)
                .Set(c => c.AckDeadlineUtc, prevAckDeadline)
                .Set(c => c.AckSlaMet, prevAckMet)
                .Set(c => c.ResolutionSlaStartedAtUtc, prevResStart)
                .Set(c => c.ResolutionSlaDeadlineUtc, prevResDeadline)
                .Set(c => c.ResolutionSlaStoppedAtUtc, prevResStopped)
                .Set(c => c.ResolutionSlaMet, prevResMet)
                .Set(c => c.SlaPolicyVersion, prevPolicyVer)
                .Set(c => c.SlaPeriods, prevSlaPeriods)
                .Set(c => c.UpdatedAtUtc, prevUpdatedAt);

            await _context.Complaints.UpdateOneAsync(
                c => c.Id == complaint.Id && c.Status == targetStatus && c.UpdatedAtUtc == now,
                rollback);
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording the dispute decision. Action was rolled back.");
        }

        complaint.Status = targetStatus;
        complaint.SupervisorDecisionReason = decisionReason;
        complaint.SupervisorDecisionAtUtc = now;
        complaint.SupervisorActorId = supervisorId;
        complaint.SupervisorActorName = supervisorName;
        complaint.UpdatedAtUtc = now;
        if (input.ApproveDispute)
        {
            complaint.ReopenedAtUtc = now;
            complaint.ReopenCount = prevReopenCount + 1;
            complaint.AcknowledgedAtUtc = null;
            complaint.ReviewDeadlineUtc = null;
            complaint.AckSlaStartedAtUtc = now;
            complaint.AckDeadlineUtc = newAckDeadline;
            complaint.AckSlaMet = null;
            complaint.ResolutionSlaStartedAtUtc = now;
            complaint.ResolutionSlaDeadlineUtc = newResDeadline;
            complaint.ResolutionSlaStoppedAtUtc = null;
            complaint.ResolutionSlaMet = null;
            complaint.SlaPolicyVersion = newPolicyVer;
            complaint.SlaPeriods = reopenedSlaPeriods!;
        }
        else
        {
            complaint.ClosedAtUtc = now;
            complaint.ClosureReason = "Supervisor upheld department resolution following dispute review.";
        }

        _dictionaryCache?.Invalidate(complaint.PublicComplaintId);

        if (_notificationService != null)
        {
            try
            {
                await _notificationService.CreateDisputeDecisionNotificationsAsync(complaint, input.ApproveDispute);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Dispute decision succeeded for {PublicId}, but notification failed.", complaint.PublicComplaintId);
            }
        }

        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<WorkflowResult<Complaint>> RequestReopeningAsync(RequestReopeningInput input, ClaimsPrincipal citizenUser)
    {
        if (!citizenUser.IsInRole(UserRole.Citizen.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only citizens may request reopening of their closed complaints.");
        }

        var citizenId = citizenUser.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(citizenId))
        {
            return WorkflowResult<Complaint>.Fail("Authentication error: Citizen identifier could not be verified.");
        }

        var reopenReason = input.ReopenReason?.Trim() ?? string.Empty;
        if (reopenReason.Length < 10)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: A mandatory reopening reason of at least 10 characters is required.");
        }
        if (reopenReason.Length > 1500)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: Reopening reason cannot exceed 1500 characters.");
        }

        var complaint = await FindComplaintSafelyAsync(input.ComplaintId);
        if (complaint == null)
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        if (complaint.CitizenId != citizenId)
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: You can only request reopening for your own complaints.");
        }

        if (!ClosedOutcomeStatuses.Contains(complaint.Status))
        {
            return WorkflowResult<Complaint>.Fail(
                $"Invalid workflow action: Reopening can only be requested on closed complaints ('ResolvedCitizenConfirmed', 'ClosedNoCitizenResponse', or 'ResolvedSupervisorUpheld'). Current status: '{complaint.Status}'.");
        }

        var now = UtcNow();
        var prevClosedStatus = complaint.Status;
        var prevStoredPreviousClosed = complaint.PreviousClosedStatus;
        var prevReopenReason = complaint.ReopenReason;
        var prevReopenRequestedAt = complaint.ReopenRequestedAtUtc;
        var prevUpdatedAt = complaint.UpdatedAtUtc;

        var update = Builders<Complaint>.Update
            .Set(c => c.Status, ComplaintStatus.ReopeningRequested)
            .Set(c => c.PreviousClosedStatus, prevClosedStatus)
            .Set(c => c.ReopenReason, reopenReason)
            .Set(c => c.ReopenRequestedAtUtc, now)
            .Set(c => c.UpdatedAtUtc, now);

        var updateResult = await _context.Complaints.UpdateOneAsync(
            c => c.Id == complaint.Id
                 && c.CitizenId == citizenId
                 && (c.Status == ComplaintStatus.ResolvedCitizenConfirmed ||
                     c.Status == ComplaintStatus.ClosedNoCitizenResponse ||
                     c.Status == ComplaintStatus.ResolvedSupervisorUpheld),
            update);

        if (updateResult.ModifiedCount == 0)
        {
            return WorkflowResult<Complaint>.Fail("Reopening request failed: Complaint status changed or a request was already submitted concurrently.");
        }

        var citizenName = citizenUser.Identity?.Name ?? "Citizen";
        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Reopening Requested",
            ActorId = citizenId,
            ActorName = citizenName,
            ActorRole = UserRole.Citizen,
            FromStatus = prevClosedStatus,
            ToStatus = ComplaintStatus.ReopeningRequested,
            Reason = reopenReason,
            PublicSummary = "Citizen requested reopening of closed complaint. Sent to Supervisor review.",
            TimestampUtc = now
        };

        try
        {
            await _context.ComplaintActions.InsertOneAsync(action);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to insert reopening request action for {PublicId}. Rolling back.", complaint.PublicComplaintId);
            var rollback = Builders<Complaint>.Update
                .Set(c => c.Status, prevClosedStatus)
                .Set(c => c.PreviousClosedStatus, prevStoredPreviousClosed)
                .Set(c => c.ReopenReason, prevReopenReason)
                .Set(c => c.ReopenRequestedAtUtc, prevReopenRequestedAt)
                .Set(c => c.UpdatedAtUtc, prevUpdatedAt);

            await _context.Complaints.UpdateOneAsync(c => c.Id == complaint.Id, rollback);
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording your reopening request. Action was rolled back.");
        }

        complaint.Status = ComplaintStatus.ReopeningRequested;
        complaint.PreviousClosedStatus = prevClosedStatus;
        complaint.ReopenReason = reopenReason;
        complaint.ReopenRequestedAtUtc = now;
        complaint.UpdatedAtUtc = now;

        _dictionaryCache?.Invalidate(complaint.PublicComplaintId);

        if (_notificationService != null)
        {
            try
            {
                await _notificationService.CreateReopeningRequestedNotificationsAsync(complaint);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Reopening request succeeded for {PublicId}, but notification failed.", complaint.PublicComplaintId);
            }
        }

        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<WorkflowResult<Complaint>> ReviewReopeningAsync(ReviewReopeningInput input, ClaimsPrincipal supervisorUser)
    {
        if (!supervisorUser.IsInRole(UserRole.Supervisor.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only Supervisors may decide reopening requests.");
        }

        var supervisorId = supervisorUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var supervisorName = supervisorUser.Identity?.Name ?? "Supervisor";

        var decisionReason = input.DecisionReason?.Trim() ?? string.Empty;
        if (decisionReason.Length < 10)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: A mandatory decision reason of at least 10 characters is required.");
        }
        if (decisionReason.Length > 1500)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: Decision reason cannot exceed 1500 characters.");
        }

        var complaint = await FindComplaintSafelyAsync(input.ComplaintId);
        if (complaint == null)
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        if (complaint.Status != ComplaintStatus.ReopeningRequested)
        {
            return WorkflowResult<Complaint>.Fail($"Invalid workflow action: Only complaints in 'ReopeningRequested' status can be reviewed. Current status: '{complaint.Status}'.");
        }

        var now = UtcNow();
        var prevStatus = complaint.Status;
        var prevClosedStatus = complaint.PreviousClosedStatus;
        var restoredClosedStatus = prevClosedStatus ?? ComplaintStatus.ClosedNoCitizenResponse;
        var prevSupReason = complaint.SupervisorDecisionReason;
        var prevSupAt = complaint.SupervisorDecisionAtUtc;
        var prevSupId = complaint.SupervisorActorId;
        var prevSupName = complaint.SupervisorActorName;
        var prevReopenedAt = complaint.ReopenedAtUtc;
        var prevReopenCount = complaint.ReopenCount;
        var prevAckAt = complaint.AcknowledgedAtUtc;
        var prevDeadline = complaint.ReviewDeadlineUtc;
        var prevAckStart = complaint.AckSlaStartedAtUtc;
        var prevAckDeadline = complaint.AckDeadlineUtc;
        var prevAckMet = complaint.AckSlaMet;
        var prevResStart = complaint.ResolutionSlaStartedAtUtc;
        var prevResDeadline = complaint.ResolutionSlaDeadlineUtc;
        var prevResStopped = complaint.ResolutionSlaStoppedAtUtc;
        var prevResMet = complaint.ResolutionSlaMet;
        var prevPolicyVer = complaint.SlaPolicyVersion;
        var prevSlaPeriods = complaint.SlaPeriods;
        var prevUpdatedAt = complaint.UpdatedAtUtc;

        var targetStatus = input.ApproveReopening
            ? ComplaintStatus.Reopened
            : restoredClosedStatus;

        UpdateDefinition<Complaint> update;
        List<SlaPeriodRecord>? reopenedSlaPeriods = null;
        DateTime? newAckDeadline = null;
        DateTime? newResDeadline = null;
        int? newPolicyVer = null;

        if (input.ApproveReopening)
        {
            var policy = await _slaService.GetActivePolicyAsync();
            var priority = complaint.OfficialPriority ?? PriorityLevel.Normal;
            var reset = _slaService.ApplyReopenSlaReset(
                complaint.SlaPeriods,
                complaint.AssignedDepartmentId,
                complaint.AssignedDepartmentName,
                priority,
                policy,
                now,
                "Reopening Approved");

            reopenedSlaPeriods = reset.UpdatedPeriods;
            newAckDeadline = reset.NewAckDeadlineUtc;
            newResDeadline = reset.NewResolutionDeadlineUtc;
            newPolicyVer = policy.Version;

            update = Builders<Complaint>.Update
                .Set(c => c.Status, ComplaintStatus.Reopened)
                .Set(c => c.SupervisorDecisionReason, decisionReason)
                .Set(c => c.SupervisorDecisionAtUtc, now)
                .Set(c => c.SupervisorActorId, supervisorId)
                .Set(c => c.SupervisorActorName, supervisorName)
                .Set(c => c.ReopenedAtUtc, now)
                .Set(c => c.ReopenCount, prevReopenCount + 1)
                .Set(c => c.AcknowledgedAtUtc, (DateTime?)null)
                .Set(c => c.ReviewDeadlineUtc, (DateTime?)null)
                .Set(c => c.PreviousClosedStatus, (ComplaintStatus?)null)
                .Set(c => c.AckSlaStartedAtUtc, now)
                .Set(c => c.AckDeadlineUtc, newAckDeadline)
                .Set(c => c.AckSlaMet, (bool?)null)
                .Set(c => c.ResolutionSlaStartedAtUtc, now)
                .Set(c => c.ResolutionSlaDeadlineUtc, newResDeadline)
                .Set(c => c.ResolutionSlaStoppedAtUtc, (DateTime?)null)
                .Set(c => c.ResolutionSlaMet, (bool?)null)
                .Set(c => c.SlaPolicyVersion, policy.Version)
                .Set(c => c.SlaPeriods, reopenedSlaPeriods)
                .Set(c => c.UpdatedAtUtc, now);
        }
        else
        {
            update = Builders<Complaint>.Update
                .Set(c => c.Status, restoredClosedStatus)
                .Set(c => c.SupervisorDecisionReason, decisionReason)
                .Set(c => c.SupervisorDecisionAtUtc, now)
                .Set(c => c.SupervisorActorId, supervisorId)
                .Set(c => c.SupervisorActorName, supervisorName)
                .Set(c => c.PreviousClosedStatus, (ComplaintStatus?)null)
                .Set(c => c.UpdatedAtUtc, now);
        }

        var updateResult = await _context.Complaints.UpdateOneAsync(
            c => c.Id == complaint.Id && c.Status == ComplaintStatus.ReopeningRequested,
            update);

        if (updateResult.ModifiedCount == 0)
        {
            return WorkflowResult<Complaint>.Fail("Reopening decision failed: Complaint status changed or was already decided concurrently.");
        }

        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = input.ApproveReopening ? "Reopening Approved" : "Reopening Rejected",
            ActorId = supervisorId,
            ActorName = supervisorName,
            ActorRole = UserRole.Supervisor,
            FromStatus = prevStatus,
            ToStatus = targetStatus,
            Reason = decisionReason,
            PublicSummary = input.ApproveReopening
                ? $"Supervisor approved complaint reopening. Returned to {complaint.AssignedDepartmentName ?? "department"} for acknowledgment."
                : $"Supervisor rejected complaint reopening request. Complaint remains closed ({restoredClosedStatus}).",
            TimestampUtc = now
        };

        try
        {
            await _context.ComplaintActions.InsertOneAsync(action);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to insert reopening decision action for {PublicId}. Rolling back.", complaint.PublicComplaintId);
            var rollback = Builders<Complaint>.Update
                .Set(c => c.Status, prevStatus)
                .Set(c => c.PreviousClosedStatus, prevClosedStatus)
                .Set(c => c.SupervisorDecisionReason, prevSupReason)
                .Set(c => c.SupervisorDecisionAtUtc, prevSupAt)
                .Set(c => c.SupervisorActorId, prevSupId)
                .Set(c => c.SupervisorActorName, prevSupName)
                .Set(c => c.ReopenedAtUtc, prevReopenedAt)
                .Set(c => c.ReopenCount, prevReopenCount)
                .Set(c => c.AcknowledgedAtUtc, prevAckAt)
                .Set(c => c.ReviewDeadlineUtc, prevDeadline)
                .Set(c => c.AckSlaStartedAtUtc, prevAckStart)
                .Set(c => c.AckDeadlineUtc, prevAckDeadline)
                .Set(c => c.AckSlaMet, prevAckMet)
                .Set(c => c.ResolutionSlaStartedAtUtc, prevResStart)
                .Set(c => c.ResolutionSlaDeadlineUtc, prevResDeadline)
                .Set(c => c.ResolutionSlaStoppedAtUtc, prevResStopped)
                .Set(c => c.ResolutionSlaMet, prevResMet)
                .Set(c => c.SlaPolicyVersion, prevPolicyVer)
                .Set(c => c.SlaPeriods, prevSlaPeriods)
                .Set(c => c.UpdatedAtUtc, prevUpdatedAt);

            await _context.Complaints.UpdateOneAsync(
                c => c.Id == complaint.Id && c.Status == targetStatus && c.UpdatedAtUtc == now,
                rollback);
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording the reopening decision. Action was rolled back.");
        }

        complaint.Status = targetStatus;
        complaint.PreviousClosedStatus = null;
        complaint.SupervisorDecisionReason = decisionReason;
        complaint.SupervisorDecisionAtUtc = now;
        complaint.SupervisorActorId = supervisorId;
        complaint.SupervisorActorName = supervisorName;
        complaint.UpdatedAtUtc = now;
        if (input.ApproveReopening)
        {
            complaint.ReopenedAtUtc = now;
            complaint.ReopenCount = prevReopenCount + 1;
            complaint.AcknowledgedAtUtc = null;
            complaint.ReviewDeadlineUtc = null;
            complaint.AckSlaStartedAtUtc = now;
            complaint.AckDeadlineUtc = newAckDeadline;
            complaint.AckSlaMet = null;
            complaint.ResolutionSlaStartedAtUtc = now;
            complaint.ResolutionSlaDeadlineUtc = newResDeadline;
            complaint.ResolutionSlaStoppedAtUtc = null;
            complaint.ResolutionSlaMet = null;
            complaint.SlaPolicyVersion = newPolicyVer;
            complaint.SlaPeriods = reopenedSlaPeriods!;
        }

        _dictionaryCache?.Invalidate(complaint.PublicComplaintId);

        if (_notificationService != null)
        {
            try
            {
                await _notificationService.CreateReopeningDecisionNotificationsAsync(complaint, input.ApproveReopening);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Reopening decision succeeded for {PublicId}, but notification failed.", complaint.PublicComplaintId);
            }
        }

        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<WorkflowResult<ComplaintFeedback>> SubmitFeedbackAsync(SubmitFeedbackInput input, ClaimsPrincipal citizenUser)
    {
        if (!citizenUser.IsInRole(UserRole.Citizen.ToString()))
        {
            return WorkflowResult<ComplaintFeedback>.Fail("Unauthorized: Only citizens may submit resolution feedback.");
        }

        var citizenId = citizenUser.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(citizenId))
        {
            return WorkflowResult<ComplaintFeedback>.Fail("Authentication error: Citizen identifier could not be verified.");
        }

        if (input.Rating < 1 || input.Rating > 5)
        {
            return WorkflowResult<ComplaintFeedback>.Fail("Validation error: Feedback rating must be between 1 and 5 stars.");
        }

        var cleanComment = string.IsNullOrWhiteSpace(input.Comment) ? null : input.Comment.Trim();
        if (cleanComment != null && cleanComment.Length > 1000)
        {
            return WorkflowResult<ComplaintFeedback>.Fail("Validation error: Feedback comment cannot exceed 1000 characters.");
        }

        var complaint = await FindComplaintSafelyAsync(input.ComplaintId);
        if (complaint == null)
        {
            return WorkflowResult<ComplaintFeedback>.Fail("Complaint was not found.");
        }

        if (complaint.CitizenId != citizenId)
        {
            return WorkflowResult<ComplaintFeedback>.Fail("Unauthorized: You can only submit feedback for your own complaints.");
        }

        if (!ClosedOutcomeStatuses.Contains(complaint.Status))
        {
            return WorkflowResult<ComplaintFeedback>.Fail(
                $"Invalid workflow action: Feedback can only be submitted after complaint closure. Current status: '{complaint.Status}'.");
        }

        if (complaint.HasCitizenFeedback)
        {
            return WorkflowResult<ComplaintFeedback>.Fail("Feedback has already been submitted for this complaint and cannot be duplicated.");
        }

        var now = UtcNow();
        var prevUpdatedAt = complaint.UpdatedAtUtc;

        var casResult = await _context.Complaints.UpdateOneAsync(
            c => c.Id == complaint.Id
                 && c.CitizenId == citizenId
                 && !c.HasCitizenFeedback
                 && (c.Status == ComplaintStatus.ResolvedCitizenConfirmed ||
                     c.Status == ComplaintStatus.ClosedNoCitizenResponse ||
                     c.Status == ComplaintStatus.ResolvedSupervisorUpheld),
            Builders<Complaint>.Update
                .Set(c => c.HasCitizenFeedback, true)
                .Set(c => c.UpdatedAtUtc, now));

        if (casResult.ModifiedCount == 0)
        {
            return WorkflowResult<ComplaintFeedback>.Fail("Feedback has already been submitted or complaint status is ineligible.");
        }

        var feedback = new ComplaintFeedback
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            CitizenId = citizenId,
            AssignedDepartmentId = complaint.AssignedDepartmentId,
            AssignedDepartmentName = complaint.AssignedDepartmentName,
            OutcomeStatusAtFeedback = complaint.Status,
            Rating = input.Rating,
            Comment = cleanComment,
            SubmittedAtUtc = now
        };

        try
        {
            await _context.ComplaintFeedbacks.InsertOneAsync(feedback);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist feedback for {PublicId}. Rolling back HasCitizenFeedback.", complaint.PublicComplaintId);
            await _context.Complaints.UpdateOneAsync(
                c => c.Id == complaint.Id,
                Builders<Complaint>.Update
                    .Set(c => c.HasCitizenFeedback, false)
                    .Set(c => c.UpdatedAtUtc, prevUpdatedAt));
            return WorkflowResult<ComplaintFeedback>.Fail("Feedback could not be recorded or was already submitted.");
        }

        var citizenName = citizenUser.Identity?.Name ?? "Citizen";
        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Citizen Feedback Submitted",
            ActorId = citizenId,
            ActorName = citizenName,
            ActorRole = UserRole.Citizen,
            FromStatus = complaint.Status,
            ToStatus = complaint.Status,
            Reason = "Citizen submitted private resolution feedback.",
            PublicSummary = "Citizen submitted private resolution feedback.",
            TimestampUtc = now
        };

        try
        {
            await _context.ComplaintActions.InsertOneAsync(action);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Feedback stored for {PublicId}, but timeline action insert failed.", complaint.PublicComplaintId);
        }

        return WorkflowResult<ComplaintFeedback>.Ok(feedback);
    }

    public async Task<PublicDashboardStats> GetPublicDashboardStatsAsync()
    {
        var totalComplaints = (int)await _context.Complaints.CountDocumentsAsync(_ => true);
        var resolvedComplaints = (int)await _context.Complaints.CountDocumentsAsync(
            c => c.Status == ComplaintStatus.ResolvedCitizenConfirmed ||
                 c.Status == ComplaintStatus.ClosedNoCitizenResponse ||
                 c.Status == ComplaintStatus.ResolvedSupervisorUpheld);

        var ratings = await _context.ComplaintFeedbacks
            .Find(_ => true)
            .Project(f => f.Rating)
            .ToListAsync();

        var totalResponses = ratings.Count;
        var averageRating = totalResponses > 0 ? Math.Round(ratings.Average(), 2) : 0.0;
        var positiveCount = ratings.Count(r => r >= 4);

        return new PublicDashboardStats(
            totalComplaints,
            resolvedComplaints,
            totalResponses,
            averageRating,
            positiveCount);
    }

    private DateTime UtcNow() => _timeProvider.GetUtcNow().UtcDateTime;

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
}
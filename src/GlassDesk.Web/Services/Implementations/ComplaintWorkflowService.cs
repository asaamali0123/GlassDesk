using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Services.Interfaces;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Services.Implementations;

public class ComplaintWorkflowService : IComplaintWorkflowService
{
    private readonly GlassDeskDbContext _context;
    private readonly ILogger<ComplaintWorkflowService> _logger;
    private const int MaxPublicIdGenerationAttempts = 5;

    public ComplaintWorkflowService(GlassDeskDbContext context, ILogger<ComplaintWorkflowService> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task<WorkflowResult<Complaint>> SubmitComplaintAsync(SubmitComplaintInput input, ClaimsPrincipal citizenUser)
    {
        // 1. Role validation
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

        // 2. Validate Category ID format and active status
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

        // 3. Prepare entities (Strictly unassigned on intake)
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
            CreatedAtUtc = DateTime.UtcNow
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
            TimestampUtc = DateTime.UtcNow
        };

        // 4. Collision-safe persistence loop with compensating rollback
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
        // 1. Role validation
        if (!verifierUser.IsInRole(UserRole.VerificationOfficer.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only Verification Officers are permitted to review and assign complaints.");
        }

        var verifierId = verifierUser.FindFirstValue(ClaimTypes.NameIdentifier);
        var verifierName = verifierUser.Identity?.Name ?? "Verification Officer";

        // 2. Priority reason validation (Rule FR-04)
        if (string.IsNullOrWhiteSpace(input.PriorityReason) || input.PriorityReason.Trim().Length < 5)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: A mandatory justification reason of at least 5 characters is required.");
        }

        // 3. Complaint retrieval & State Machine Guard (Rule FR-16)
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

        // 4. Department ID validation & active status check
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

        // 5. Snapshot previous state for compensating rollback
        var previousStatus = complaint.Status;
        var previousPriority = complaint.OfficialPriority;
        var previousReason = complaint.PriorityReason;
        var previousDeptId = complaint.AssignedDepartmentId;
        var previousDeptName = complaint.AssignedDepartmentName;
        var previousUpdatedAt = complaint.UpdatedAtUtc;

        // 6. Execute Phase 1: Update Complaint
        var update = Builders<Complaint>.Update
            .Set(c => c.Status, ComplaintStatus.VerifiedAssigned)
            .Set(c => c.OfficialPriority, input.OfficialPriority)
            .Set(c => c.PriorityReason, input.PriorityReason.Trim())
            .Set(c => c.AssignedDepartmentId, department.Id)
            .Set(c => c.AssignedDepartmentName, department.Name)
            .Set(c => c.UpdatedAtUtc, DateTime.UtcNow);

        await _context.Complaints.UpdateOneAsync(c => c.Id == complaint.Id, update);

        // 7. Execute Phase 2: Insert Timeline Action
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
            TimestampUtc = DateTime.UtcNow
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
                .Set(c => c.UpdatedAtUtc, previousUpdatedAt);

            await _context.Complaints.UpdateOneAsync(c => c.Id == complaint.Id, rollback);
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording the action history. Verification was rolled back.");
        }

        complaint.Status = ComplaintStatus.VerifiedAssigned;
        complaint.OfficialPriority = input.OfficialPriority;
        complaint.PriorityReason = input.PriorityReason.Trim();
        complaint.AssignedDepartmentId = department.Id;
        complaint.AssignedDepartmentName = department.Name;

        _logger.LogInformation("Complaint {PublicId} successfully verified by {Verifier} and routed to {Dept}",
            complaint.PublicComplaintId, verifierName, department.Name);

        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<WorkflowResult<Complaint>> AcknowledgeComplaintAsync(AcknowledgeComplaintInput input, ClaimsPrincipal officerUser)
    {
        // 1. Role validation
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

        // 2. Safe complaint retrieval
        Complaint? complaint = null;
        if (ObjectId.TryParse(input.ComplaintId, out _))
        {
            complaint = await _context.Complaints
                .Find(c => c.Id == input.ComplaintId)
                .FirstOrDefaultAsync();
        }
        if (complaint == null)
        {
            complaint = await _context.Complaints
                .Find(c => c.PublicComplaintId == input.ComplaintId)
                .FirstOrDefaultAsync();
        }

        if (complaint == null)
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        // 3. Department ownership enforcement
        if (complaint.AssignedDepartmentId != officerDeptId)
        {
            _logger.LogWarning("Cross-department acknowledgment rejected: Officer from dept {OfficerDept} attempted to acknowledge complaint {PublicId} assigned to {AssignedDept}.",
                officerDeptId, complaint.PublicComplaintId, complaint.AssignedDepartmentId);
            return WorkflowResult<Complaint>.Fail("Unauthorized: This complaint is assigned to another department.");
        }

        // 4. State transition rules
        if (complaint.Status == ComplaintStatus.InProgress)
        {
            _logger.LogWarning("Repeated acknowledgment rejected: Complaint {PublicId} is already InProgress.", complaint.PublicComplaintId);
            return WorkflowResult<Complaint>.Fail($"Complaint {complaint.PublicComplaintId} has already been acknowledged and is currently InProgress.");
        }

        if (complaint.Status != ComplaintStatus.VerifiedAssigned)
        {
            _logger.LogWarning("Invalid acknowledgment transition: Complaint {PublicId} is in status {Status}, not VerifiedAssigned.",
                complaint.PublicComplaintId, complaint.Status);
            return WorkflowResult<Complaint>.Fail($"Invalid workflow action: Only complaints in 'VerifiedAssigned' status can be acknowledged. Current status: '{complaint.Status}'.");
        }

        // 5. Snapshot previous state for compensating rollback
        var previousStatus = complaint.Status;
        var previousAcknowledgedAt = complaint.AcknowledgedAtUtc;
        var previousUpdatedAt = complaint.UpdatedAtUtc;
        var now = DateTime.UtcNow;

        // 6. Update Complaint with atomic status protection (GD-PERF-01)
        var update = Builders<Complaint>.Update
            .Set(c => c.Status, ComplaintStatus.InProgress)
            .Set(c => c.AcknowledgedAtUtc, now)
            .Set(c => c.UpdatedAtUtc, now);

        var updateResult = await _context.Complaints.UpdateOneAsync(
            c => c.Id == complaint.Id && c.Status == ComplaintStatus.VerifiedAssigned,
            update
        );

        if (updateResult.ModifiedCount == 0)
        {
            _logger.LogWarning("Atomic acknowledgment failed: Complaint {PublicId} status is no longer VerifiedAssigned or was modified concurrently.",
                complaint.PublicComplaintId);
            return WorkflowResult<Complaint>.Fail("Acknowledgment failed: Complaint status has changed or was modified concurrently.");
        }

        // 7. Insert Timeline Action with private notes protection (GD-SEC-01)
        var officerId = officerUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var officerName = officerUser.Identity?.Name ?? "Department Officer";
        var safePublicMessage = $"Complaint acknowledged by {complaint.AssignedDepartmentName ?? "department"}. Investigation and operational work initiated.";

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
                .Set(c => c.UpdatedAtUtc, previousUpdatedAt);

            await _context.Complaints.UpdateOneAsync(c => c.Id == complaint.Id, rollback);
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording the action history. Acknowledgment was rolled back.");
        }

        complaint.Status = ComplaintStatus.InProgress;
        complaint.AcknowledgedAtUtc = now;
        complaint.UpdatedAtUtc = now;

        _logger.LogInformation("Complaint {PublicId} successfully acknowledged by Officer {Officer} ({Dept})",
            complaint.PublicComplaintId, officerName, officerDeptId);

        return WorkflowResult<Complaint>.Ok(complaint);
    }

    public async Task<WorkflowResult<Complaint>> AddProgressUpdateAsync(AddProgressUpdateInput input, ClaimsPrincipal officerUser)
    {
        // 1. Role validation
        if (!officerUser.IsInRole(UserRole.DepartmentOfficer.ToString()))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Only Department Officers are permitted to add progress updates.");
        }

        var officerDeptId = officerUser.FindFirstValue("DepartmentId");
        if (string.IsNullOrEmpty(officerDeptId))
        {
            return WorkflowResult<Complaint>.Fail("Unauthorized: Officer is not assigned to any department.");
        }

        // 2. Validation of progress update message
        if (string.IsNullOrWhiteSpace(input.PublicSummary) || input.PublicSummary.Trim().Length < 5)
        {
            return WorkflowResult<Complaint>.Fail("Validation error: A meaningful public progress update of at least 5 characters is required.");
        }

        // 3. Safe complaint retrieval
        Complaint? complaint = null;
        if (ObjectId.TryParse(input.ComplaintId, out _))
        {
            complaint = await _context.Complaints
                .Find(c => c.Id == input.ComplaintId)
                .FirstOrDefaultAsync();
        }
        if (complaint == null)
        {
            complaint = await _context.Complaints
                .Find(c => c.PublicComplaintId == input.ComplaintId)
                .FirstOrDefaultAsync();
        }

        if (complaint == null)
        {
            return WorkflowResult<Complaint>.Fail("Complaint was not found.");
        }

        // 4. Department ownership enforcement
        if (complaint.AssignedDepartmentId != officerDeptId)
        {
            _logger.LogWarning("Cross-department progress update rejected: Officer from dept {OfficerDept} attempted to update complaint {PublicId} assigned to {AssignedDept}.",
                officerDeptId, complaint.PublicComplaintId, complaint.AssignedDepartmentId);
            return WorkflowResult<Complaint>.Fail("Unauthorized: This complaint is assigned to another department.");
        }

        // 5. State guard: must be InProgress
        if (complaint.Status != ComplaintStatus.InProgress)
        {
            _logger.LogWarning("Invalid progress update transition: Complaint {PublicId} is in status {Status}, not InProgress.",
                complaint.PublicComplaintId, complaint.Status);
            return WorkflowResult<Complaint>.Fail($"Invalid workflow action: Progress updates can only be added to complaints currently 'InProgress'. Current status: '{complaint.Status}'.");
        }

        // 6. Update Complaint timestamp (Status remains InProgress!)
        var now = DateTime.UtcNow;
        var previousUpdatedAt = complaint.UpdatedAtUtc;

        await _context.Complaints.UpdateOneAsync(
            c => c.Id == complaint.Id,
            Builders<Complaint>.Update.Set(c => c.UpdatedAtUtc, now)
        );

        // 7. Insert Timeline Action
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
                c => c.Id == complaint.Id,
                Builders<Complaint>.Update.Set(c => c.UpdatedAtUtc, previousUpdatedAt)
            );
            return WorkflowResult<Complaint>.Fail("A consistency error occurred while recording the progress update. Update was rolled back.");
        }

        complaint.UpdatedAtUtc = now;
        _logger.LogInformation("Progress update added to complaint {PublicId} by Officer {Officer}", complaint.PublicComplaintId, officerName);
        return WorkflowResult<Complaint>.Ok(complaint);
    }
}
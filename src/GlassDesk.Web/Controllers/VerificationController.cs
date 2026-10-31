using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Controllers;

[Authorize(Roles = "VerificationOfficer")]
public class VerificationController : Controller
{
    private readonly GlassDeskDbContext _context;
    private readonly ILogger<VerificationController> _logger;

    public VerificationController(GlassDeskDbContext context, ILogger<VerificationController> logger)
    {
        _context = context;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Queue()
    {
        // Retrieve complaints awaiting initial verification
        var pendingComplaints = await _context.Complaints
            .Find(c => c.Status == ComplaintStatus.Submitted)
            .SortBy(c => c.CreatedAtUtc)
            .ToListAsync();

        return View(pendingComplaints);
    }

    [HttpGet]
    public async Task<IActionResult> Review(string id)
    {
        var complaint = await _context.Complaints
            .Find(c => c.Id == id)
            .FirstOrDefaultAsync();

        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found.";
            return RedirectToAction(nameof(Queue));
        }

        // State Machine Guard: Only allow review for Submitted complaints
        if (complaint.Status != ComplaintStatus.Submitted && complaint.Status != ComplaintStatus.UnderVerification)
        {
            TempData["ErrorMessage"] = $"Complaint {complaint.PublicComplaintId} is currently '{complaint.Status}' and cannot be processed in verification.";
            return RedirectToAction(nameof(Queue));
        }

        var model = new ReviewComplaintViewModel
        {
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            Title = complaint.Title,
            Description = complaint.Description,
            CategoryName = complaint.CategoryName,
            ApproximateArea = complaint.ApproximateArea,
            CitizenUrgency = complaint.CitizenUrgency,
            CreatedAtUtc = complaint.CreatedAtUtc,
            AssignedDepartmentId = complaint.AssignedDepartmentId ?? string.Empty,
            OfficialPriority = PriorityLevel.Normal,
            Departments = await GetDepartmentSelectListAsync()
        };

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Assign(ReviewComplaintViewModel model)
    {
        if (!ModelState.IsValid)
        {
            model.Departments = await GetDepartmentSelectListAsync();
            return View("Review", model);
        }

        var complaint = await _context.Complaints
            .Find(c => c.Id == model.ComplaintId)
            .FirstOrDefaultAsync();

        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found.";
            return RedirectToAction(nameof(Queue));
        }

        // STRICT STATE MACHINE GUARD (FR-16): Prevent invalid status transitions
        if (complaint.Status != ComplaintStatus.Submitted && complaint.Status != ComplaintStatus.UnderVerification)
        {
            _logger.LogWarning("Invalid state transition rejected: Complaint {PublicId} is in status {Status}, cannot transition to VerifiedAssigned.",
                complaint.PublicComplaintId, complaint.Status);

            TempData["ErrorMessage"] = $"Invalid Workflow Action: Complaint {complaint.PublicComplaintId} is currently '{complaint.Status}' and cannot be re-verified.";
            return RedirectToAction(nameof(Queue));
        }

        // Verify that target department exists AND is active
        var department = await _context.Departments
            .Find(d => d.Id == model.AssignedDepartmentId && d.IsActive)
            .FirstOrDefaultAsync();

        if (department == null)
        {
            ModelState.AddModelError("AssignedDepartmentId", "Selected department is invalid or currently inactive.");
            model.Departments = await GetDepartmentSelectListAsync();
            return View("Review", model);
        }

        var verifierId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var verifierName = User.Identity?.Name ?? "Verification Officer";

        // Update Complaint status to VerifiedAssigned
        var update = Builders<Complaint>.Update
            .Set(c => c.Status, ComplaintStatus.VerifiedAssigned)
            .Set(c => c.OfficialPriority, model.OfficialPriority)
            .Set(c => c.PriorityReason, model.PriorityReason.Trim())
            .Set(c => c.AssignedDepartmentId, department.Id)
            .Set(c => c.AssignedDepartmentName, department.Name)
            .Set(c => c.UpdatedAtUtc, DateTime.UtcNow);

        await _context.Complaints.UpdateOneAsync(c => c.Id == complaint.Id, update);

        // Record verification transition in ComplaintActions
        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Verification & Routing",
            ActorId = verifierId,
            ActorName = verifierName,
            ActorRole = UserRole.VerificationOfficer,
            FromStatus = complaint.Status,
            ToStatus = ComplaintStatus.VerifiedAssigned,
            Reason = model.PriorityReason.Trim(),
            PublicSummary = $"Complaint verified. Official priority set to '{model.OfficialPriority}' and routed to {department.Name}.",
            TimestampUtc = DateTime.UtcNow
        };

        await _context.ComplaintActions.InsertOneAsync(action);

        _logger.LogInformation("Complaint {PublicId} successfully verified by {VerifierName} and assigned to {Department}",
            complaint.PublicComplaintId, verifierName, department.Name);

        TempData["SuccessMessage"] = $"Complaint {complaint.PublicComplaintId} has been verified and routed to {department.Name}.";
        return RedirectToAction(nameof(Queue));
    }

    private async Task<List<SelectListItem>> GetDepartmentSelectListAsync()
    {
        var departments = await _context.Departments
            .Find(d => d.IsActive)
            .SortBy(d => d.Name)
            .ToListAsync();

        return departments.Select(d => new SelectListItem
        {
            Value = d.Id,
            Text = d.Name
        }).ToList();
    }
}
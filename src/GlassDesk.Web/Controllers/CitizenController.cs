using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Controllers;

[Authorize(Roles = "Citizen")]
public class CitizenController : Controller
{
    private readonly GlassDeskDbContext _context;
    private readonly IComplaintWorkflowService _workflowService;
    private readonly IEvidenceService? _evidenceService;

    public CitizenController(
        GlassDeskDbContext context,
        IComplaintWorkflowService workflowService,
        IEvidenceService? evidenceService = null)
    {
        _context = context;
        _workflowService = workflowService;
        _evidenceService = evidenceService;
    }

    [HttpGet]
    public async Task<IActionResult> Submit()
    {
        var model = new SubmitComplaintViewModel
        {
            Categories = await GetCategorySelectListAsync()
        };
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Submit(SubmitComplaintViewModel model)
    {
        if (!ModelState.IsValid)
        {
            model.Categories = await GetCategorySelectListAsync();
            return View(model);
        }

        var uploadedFiles = model.EvidenceFiles?.Where(f => f != null).ToList() ?? new List<Microsoft.AspNetCore.Http.IFormFile>();

        if (uploadedFiles.Count > 0 && _evidenceService != null)
        {
            var batchValidation = _evidenceService.ValidateUploadBatch(uploadedFiles);
            if (!batchValidation.Success)
            {
                ModelState.AddModelError(nameof(model.EvidenceFiles), batchValidation.ErrorMessage ?? "Invalid evidence file.");
                model.Categories = await GetCategorySelectListAsync();
                return View(model);
            }
        }

        var input = new SubmitComplaintInput(
            model.Title,
            model.Description,
            model.ApproximateArea,
            model.CategoryId,
            model.CitizenUrgency
        );

        var result = await _workflowService.SubmitComplaintAsync(input, User);

        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.ErrorMessage ?? "Submission failed.");
            model.Categories = await GetCategorySelectListAsync();
            return View(model);
        }

        var createdComplaint = result.Value!;

        if (uploadedFiles.Count > 0 && _evidenceService != null)
        {
            var uploadResult = await _evidenceService.UploadEvidenceAsync(
                new UploadEvidenceInput(
                    createdComplaint.Id,
                    EvidenceType.CitizenInitial,
                    IsInternal: false,
                    Caption: model.EvidenceCaption,
                    Files: uploadedFiles),
                User);

            if (!uploadResult.Success)
            {
                TempData["SuccessMessage"] =
                    $"Your complaint was submitted (Reference ID: {createdComplaint.PublicComplaintId}), but evidence upload failed: {uploadResult.ErrorMessage}";
                return RedirectToAction(nameof(Details), new { id = createdComplaint.PublicComplaintId });
            }

            TempData["SuccessMessage"] =
                $"Your complaint and {uploadResult.Value!.Count} supporting evidence file(s) were submitted! Public Reference ID: {createdComplaint.PublicComplaintId}";
            return RedirectToAction(nameof(MyComplaints));
        }

        TempData["SuccessMessage"] = $"Your complaint has been submitted successfully! Your Public Reference ID is: {createdComplaint.PublicComplaintId}";
        return RedirectToAction(nameof(MyComplaints));
    }

    [HttpGet]
    public async Task<IActionResult> MyComplaints()
    {
        var citizenId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        var complaints = await _context.Complaints
            .Find(c => c.CitizenId == citizenId)
            .SortByDescending(c => c.CreatedAtUtc)
            .ToListAsync();

        return View(complaints);
    }

    [HttpGet]
    public async Task<IActionResult> Details(string id)
    {
        var citizenId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var complaint = await FindOwnedComplaintSafelyAsync(id, citizenId);

        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to view it.";
            return RedirectToAction(nameof(MyComplaints));
        }

        var rawActions = await _context.ComplaintActions
            .Find(a => a.ComplaintId == complaint.Id)
            .SortBy(a => a.TimestampUtc)
            .ToListAsync();

        // Citizen privacy defense-in-depth: strip InternalNotes and staff personal names
        var publicTimeline = rawActions.Select(a => new ComplaintAction
        {
            Id = a.Id,
            ComplaintId = a.ComplaintId,
            PublicComplaintId = a.PublicComplaintId,
            ActionType = a.ActionType,
            ActorId = string.Empty,
            ActorName = string.Empty,
            ActorRole = a.ActorRole,
            FromStatus = a.FromStatus,
            ToStatus = a.ToStatus,
            Reason = a.Reason,
            PublicSummary = a.PublicSummary,
            InternalNotes = null,
            FromDepartmentId = a.FromDepartmentId,
            FromDepartmentName = a.FromDepartmentName,
            ToDepartmentId = a.ToDepartmentId,
            ToDepartmentName = a.ToDepartmentName,
            PreviousAcknowledgedAtUtc = null,
            TimestampUtc = a.TimestampUtc
        }).ToList();

        var evidenceItems = new List<EvidenceItemViewModel>();
        if (_evidenceService != null)
        {
            var evidenceResult = await _evidenceService.GetVisibleEvidenceForComplaintAsync(complaint.Id, User);
            if (evidenceResult.Success && evidenceResult.Value != null)
            {
                evidenceItems = evidenceResult.Value
                    .Select(e => EvidenceItemViewModel.FromEntity(e, includeStaffAttribution: false))
                    .ToList();
            }
        }

        var existingFeedback = complaint.HasCitizenFeedback
            ? await _context.ComplaintFeedbacks
                .Find(f => f.ComplaintId == complaint.Id && f.CitizenId == citizenId)
                .FirstOrDefaultAsync()
            : null;

        ViewBag.Timeline = publicTimeline;
        ViewBag.EvidenceItems = evidenceItems;
        ViewBag.ExistingFeedback = existingFeedback;
        ViewBag.EvidenceUploadModel = new CitizenEvidenceUploadViewModel
        {
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId
        };

        return View(complaint);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UploadEvidence(CitizenEvidenceUploadViewModel model)
    {
        var citizenId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var complaint = await FindOwnedComplaintSafelyAsync(model.ComplaintId, citizenId);

        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to upload evidence.";
            return RedirectToAction(nameof(MyComplaints));
        }

        if (_evidenceService == null)
        {
            TempData["ErrorMessage"] = "Evidence storage service is currently unavailable.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        var files = model.Files?.Where(f => f != null).ToList() ?? new List<Microsoft.AspNetCore.Http.IFormFile>();
        if (files.Count == 0)
        {
            TempData["ErrorMessage"] = "Please select at least one evidence file (.jpg, .jpeg, .png, .webp, or .pdf).";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        var uploadResult = await _evidenceService.UploadEvidenceAsync(
            new UploadEvidenceInput(
                complaint.Id,
                EvidenceType.CitizenFollowUp,
                IsInternal: false,
                Caption: model.Caption,
                Files: files),
            User);

        if (!uploadResult.Success)
        {
            TempData["ErrorMessage"] = uploadResult.ErrorMessage ?? "Evidence upload failed.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        TempData["SuccessMessage"] = $"Uploaded {uploadResult.Value!.Count} protected evidence file(s) to complaint {complaint.PublicComplaintId}.";
        return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AcceptResolution(string complaintId, string? note)
    {
        var citizenId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var complaint = await FindOwnedComplaintSafelyAsync(complaintId, citizenId);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to accept its resolution.";
            return RedirectToAction(nameof(MyComplaints));
        }

        var result = await _workflowService.AcceptResolutionAsync(new AcceptResolutionInput(complaint.Id, note), User);
        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Could not accept resolution.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        TempData["SuccessMessage"] = $"Thank you! Complaint {complaint.PublicComplaintId} is now marked Resolved (Citizen Confirmed).";
        return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DisputeResolution(CitizenDisputeViewModel model)
    {
        var citizenId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var complaint = await FindOwnedComplaintSafelyAsync(model.ComplaintId, citizenId);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to dispute its resolution.";
            return RedirectToAction(nameof(MyComplaints));
        }

        if (!ModelState.IsValid)
        {
            var errMsg = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
            TempData["ErrorMessage"] = string.IsNullOrWhiteSpace(errMsg) ? "Please provide a valid dispute reason (minimum 10 characters)." : errMsg;
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        var result = await _workflowService.DisputeResolutionAsync(new DisputeResolutionInput(complaint.Id, model.DisputeReason), User);
        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Could not submit dispute.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        TempData["SuccessMessage"] = $"Your dispute for {complaint.PublicComplaintId} has been escalated for Supervisor review.";
        return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestReopening(CitizenReopenRequestViewModel model)
    {
        var citizenId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var complaint = await FindOwnedComplaintSafelyAsync(model.ComplaintId, citizenId);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to request reopening.";
            return RedirectToAction(nameof(MyComplaints));
        }

        if (!ModelState.IsValid)
        {
            var errMsg = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
            TempData["ErrorMessage"] = string.IsNullOrWhiteSpace(errMsg) ? "Please provide a valid reopening reason (minimum 10 characters)." : errMsg;
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        var result = await _workflowService.RequestReopeningAsync(new RequestReopeningInput(complaint.Id, model.ReopenReason), User);
        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Could not submit reopening request.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        TempData["SuccessMessage"] = $"Your reopening request for {complaint.PublicComplaintId} has been submitted for Supervisor review.";
        return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SubmitFeedback(CitizenFeedbackViewModel model)
    {
        var citizenId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var complaint = await FindOwnedComplaintSafelyAsync(model.ComplaintId, citizenId);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to submit feedback.";
            return RedirectToAction(nameof(MyComplaints));
        }

        if (!ModelState.IsValid)
        {
            var errMsg = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
            TempData["ErrorMessage"] = string.IsNullOrWhiteSpace(errMsg) ? "Please select a valid star rating (1 to 5)." : errMsg;
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        var result = await _workflowService.SubmitFeedbackAsync(new SubmitFeedbackInput(complaint.Id, model.Rating, model.Comment), User);
        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Could not save feedback.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        TempData["SuccessMessage"] = "Thank you! Your private satisfaction feedback has been recorded.";
        return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
    }

    private async Task<Complaint?> FindOwnedComplaintSafelyAsync(string id, string citizenId)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var complaint = await _context.Complaints
            .Find(c => c.PublicComplaintId == id && c.CitizenId == citizenId)
            .FirstOrDefaultAsync();

        if (complaint == null && ObjectId.TryParse(id, out _))
        {
            complaint = await _context.Complaints
                .Find(c => c.Id == id && c.CitizenId == citizenId)
                .FirstOrDefaultAsync();
        }

        return complaint;
    }

    private async Task<List<SelectListItem>> GetCategorySelectListAsync()
    {
        var categories = await _context.Categories
            .Find(c => c.IsActive)
            .SortBy(c => c.Name)
            .ToListAsync();

        return categories.Select(c => new SelectListItem
        {
            Value = c.Id,
            Text = $"{c.Name} ({c.DefaultDepartmentName})"
        }).ToList();
    }
}
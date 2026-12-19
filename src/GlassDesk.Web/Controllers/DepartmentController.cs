using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Dsa;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Controllers;

[Authorize(Roles = "DepartmentOfficer")]
public class DepartmentController : Controller
{
    private readonly GlassDeskDbContext _context;
    private readonly IComplaintWorkflowService _workflowService;
    private readonly ILogger<DepartmentController> _logger;
    private readonly IEvidenceService? _evidenceService;
    private readonly ISlaService? _slaService;
    private readonly IPredictiveAnalyticsService? _predictiveService;
    private readonly TimeProvider _timeProvider;

    public DepartmentController(
        GlassDeskDbContext context,
        IComplaintWorkflowService workflowService,
        ILogger<DepartmentController> logger,
        IEvidenceService? evidenceService = null,
        ISlaService? slaService = null,
        TimeProvider? timeProvider = null,
        IPredictiveAnalyticsService? predictiveService = null)
    {
        _context = context;
        _workflowService = workflowService;
        _logger = logger;
        _evidenceService = evidenceService;
        _slaService = slaService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _predictiveService = predictiveService;
    }

    [HttpGet]
    public async Task<IActionResult> Queue(string? filter, string? q, string? priority)
    {
        var departmentId = User.FindFirstValue("DepartmentId");
        var departmentName = User.FindFirstValue("DepartmentName") ?? "Department";

        if (string.IsNullOrEmpty(departmentId))
        {
            TempData["ErrorMessage"] = "Unauthorized: No department assignment found for your staff account.";
            return RedirectToAction("Index", "Home");
        }

        var activeStatuses = new[]
        {
            ComplaintStatus.VerifiedAssigned,
            ComplaintStatus.Transferred,
            ComplaintStatus.Reopened,
            ComplaintStatus.InProgress
        };

        var allActiveFilter = Builders<Complaint>.Filter.And(
            Builders<Complaint>.Filter.Eq(c => c.AssignedDepartmentId, departmentId),
            Builders<Complaint>.Filter.In(c => c.Status, activeStatuses)
        );

        var allActiveComplaints = await _context.Complaints
            .Find(allActiveFilter)
            .ToListAsync();

        var priorityQueue = ComplaintPriorityQueue.FromComplaints(allActiveComplaints);
        var heapOrderedComplaints = priorityQueue.ToOrderedList();
        var nextTask = priorityQueue.IsEmpty ? null : priorityQueue.Peek();

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var overdueIds = heapOrderedComplaints
            .Where(c => IsComplaintOverdue(c, now))
            .Select(c => c.Id)
            .ToHashSet();

        var searchedComplaints = ComplaintSearchEngine.SearchComplaints(heapOrderedComplaints, q, filter == "overdue" ? null : filter, priority);
        var normalizedFilter = filter?.ToLowerInvariant();
        var filteredComplaints = normalizedFilter switch
        {
            "verified" => searchedComplaints.Where(c => c.Status == ComplaintStatus.VerifiedAssigned).ToList(),
            "transferred" => searchedComplaints.Where(c => c.Status == ComplaintStatus.Transferred).ToList(),
            "reopened" => searchedComplaints.Where(c => c.Status == ComplaintStatus.Reopened).ToList(),
            "progress" => searchedComplaints.Where(c => c.Status == ComplaintStatus.InProgress).ToList(),
            "overdue" => searchedComplaints.Where(c => overdueIds.Contains(c.Id)).ToList(),
            _ => searchedComplaints
        };

        var viewModel = new DepartmentQueueViewModel
        {
            DepartmentId = departmentId,
            DepartmentName = departmentName,
            Complaints = filteredComplaints,
            CurrentFilter = normalizedFilter,
            SearchQuery = q,
            PriorityFilter = priority,
            AllActiveCount = allActiveComplaints.Count,
            VerifiedAssignedCount = allActiveComplaints.Count(c => c.Status == ComplaintStatus.VerifiedAssigned),
            TransferredCount = allActiveComplaints.Count(c => c.Status == ComplaintStatus.Transferred),
            ReopenedCount = allActiveComplaints.Count(c => c.Status == ComplaintStatus.Reopened),
            InProgressCount = allActiveComplaints.Count(c => c.Status == ComplaintStatus.InProgress),
            OverdueComplaintIds = overdueIds,
            NextRecommendedTask = nextTask
        };

        return View(viewModel);
    }

    [HttpGet]
    public async Task<IActionResult> Details(string id)
    {
        var departmentId = User.FindFirstValue("DepartmentId");
        if (string.IsNullOrEmpty(departmentId))
        {
            TempData["ErrorMessage"] = "Unauthorized: No department assignment found for your staff account.";
            return RedirectToAction("Index", "Home");
        }

        var complaint = await FindOwnedComplaintSafelyAsync(id, departmentId);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to view it.";
            return RedirectToAction(nameof(Queue));
        }

        var viewModel = await BuildDetailViewModelAsync(complaint, departmentId);
        return View(viewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Acknowledge(string id, string? notes)
    {
        var input = new AcknowledgeComplaintInput(id, notes);
        var result = await _workflowService.AcknowledgeComplaintAsync(input, User);

        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.ErrorMessage;
            return RedirectToAction(nameof(Details), new { id });
        }

        TempData["SuccessMessage"] = $"Complaint {result.Value!.PublicComplaintId} acknowledged. Work is now InProgress.";
        return RedirectToAction(nameof(Details), new { id = result.Value.PublicComplaintId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RejectTransfer(string id, string rejectionReason, string? internalNotes)
    {
        var input = new RejectTransferInput(id, rejectionReason, internalNotes);
        var result = await _workflowService.RejectTransferAsync(input, User);

        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.ErrorMessage;
            return RedirectToAction(nameof(Details), new { id });
        }

        TempData["SuccessMessage"] = $"Complaint {result.Value!.PublicComplaintId} transfer was rejected and returned to {result.Value.AssignedDepartmentName}.";
        return RedirectToAction(nameof(Queue));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddProgress(AddProgressUpdateViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return await BuildDetailViewWithErrorsAsync(model.ComplaintId, model);
        }

        var input = new AddProgressUpdateInput(model.ComplaintId, model.PublicSummary, model.InternalNotes);
        var result = await _workflowService.AddProgressUpdateAsync(input, User);

        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.ErrorMessage ?? "Failed to add progress update.");
            return await BuildDetailViewWithErrorsAsync(model.ComplaintId, model);
        }

        TempData["SuccessMessage"] = "Progress update successfully logged on the timeline.";
        return RedirectToAction(nameof(Details), new { id = result.Value!.PublicComplaintId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SubmitResolution(SubmitResolutionViewModel model)
    {
        var departmentId = User.FindFirstValue("DepartmentId");
        if (string.IsNullOrEmpty(departmentId))
        {
            TempData["ErrorMessage"] = "Unauthorized: No department assignment found for your staff account.";
            return RedirectToAction("Index", "Home");
        }

        var complaint = await FindOwnedComplaintSafelyAsync(model.ComplaintId, departmentId);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to submit resolution.";
            return RedirectToAction(nameof(Queue));
        }

        if (!ModelState.IsValid)
        {
            var errMsg = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
            TempData["ErrorMessage"] = string.IsNullOrWhiteSpace(errMsg) ? "Please provide a valid resolution summary (minimum 10 characters)." : errMsg;
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        var result = await _workflowService.SubmitResolutionAsync(
            new SubmitResolutionInput(complaint.Id, model.ResolutionSummary, model.InternalNotes),
            User);

        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Resolution submission failed.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        TempData["SuccessMessage"] =
            $"Resolution submitted for {result.Value!.PublicComplaintId}. Citizen 7-day review window is active until {result.Value.ReviewDeadlineUtc:MMM dd, yyyy HH:mm} UTC.";
        return RedirectToAction(nameof(Details), new { id = result.Value.PublicComplaintId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UploadEvidence(DepartmentEvidenceUploadViewModel model)
    {
        var departmentId = User.FindFirstValue("DepartmentId");
        if (string.IsNullOrEmpty(departmentId))
        {
            TempData["ErrorMessage"] = "Unauthorized: No department assignment found for your staff account.";
            return RedirectToAction("Index", "Home");
        }

        var complaint = await FindOwnedComplaintSafelyAsync(model.ComplaintId, departmentId);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to upload evidence.";
            return RedirectToAction(nameof(Queue));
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
                model.EvidenceType,
                model.IsInternal,
                model.Caption,
                files),
            User);

        if (!uploadResult.Success)
        {
            TempData["ErrorMessage"] = uploadResult.ErrorMessage ?? "Evidence upload failed.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        TempData["SuccessMessage"] = $"Uploaded {uploadResult.Value!.Count} protected evidence file(s).";
        return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteEvidence(string complaintId, string evidenceId)
    {
        var departmentId = User.FindFirstValue("DepartmentId");
        if (string.IsNullOrEmpty(departmentId))
        {
            TempData["ErrorMessage"] = "Unauthorized: No department assignment found for your staff account.";
            return RedirectToAction("Index", "Home");
        }

        var complaint = await FindOwnedComplaintSafelyAsync(complaintId, departmentId);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to manage its evidence.";
            return RedirectToAction(nameof(Queue));
        }

        if (_evidenceService == null)
        {
            TempData["ErrorMessage"] = "Evidence storage service is currently unavailable.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        if (complaint.Status != ComplaintStatus.InProgress)
        {
            TempData["ErrorMessage"] = $"Evidence can only be removed while complaint is 'InProgress'. Current status: '{complaint.Status}'.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        var deleteResult = await _evidenceService.SoftDeleteEvidenceAsync(evidenceId, User);
        if (!deleteResult.Success)
        {
            TempData["ErrorMessage"] = deleteResult.ErrorMessage ?? "Could not remove evidence file.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        TempData["SuccessMessage"] = "Evidence file removed successfully.";
        return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
    }

    [HttpGet]
    public async Task<IActionResult> Transfer(string id)
    {
        var departmentId = User.FindFirstValue("DepartmentId");
        if (string.IsNullOrEmpty(departmentId))
        {
            TempData["ErrorMessage"] = "Unauthorized: No department assignment found for your staff account.";
            return RedirectToAction("Index", "Home");
        }

        var complaint = await FindOwnedComplaintSafelyAsync(id, departmentId);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to transfer it.";
            return RedirectToAction(nameof(Queue));
        }

        if (complaint.Status == ComplaintStatus.Transferred)
        {
            TempData["ErrorMessage"] = "This complaint is in 'Transferred' status and must be acknowledged or returned to sender from complaint details before another transfer can occur.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        if (complaint.Status != ComplaintStatus.VerifiedAssigned && complaint.Status != ComplaintStatus.InProgress)
        {
            TempData["ErrorMessage"] = $"Only complaints in 'VerifiedAssigned' or 'InProgress' status can be transferred. Current status: '{complaint.Status}'.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        var viewModel = new TransferComplaintViewModel
        {
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ComplaintTitle = complaint.Title,
            CategoryName = complaint.CategoryName,
            ApproximateArea = complaint.ApproximateArea,
            CurrentStatus = complaint.Status,
            CurrentDepartmentId = departmentId,
            CurrentDepartmentName = complaint.AssignedDepartmentName ?? User.FindFirstValue("DepartmentName") ?? "Current Department",
            AvailableDepartments = await GetDestinationDepartmentSelectListAsync(departmentId)
        };

        return View(viewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Transfer(TransferComplaintViewModel model)
    {
        var departmentId = User.FindFirstValue("DepartmentId");
        if (string.IsNullOrEmpty(departmentId))
        {
            TempData["ErrorMessage"] = "Unauthorized: No department assignment found for your staff account.";
            return RedirectToAction("Index", "Home");
        }

        if (!ModelState.IsValid)
        {
            return await RebuildTransferViewAsync(model, departmentId);
        }

        var input = new TransferComplaintInput(
            model.ComplaintId,
            model.DestinationDepartmentId,
            model.TransferReason,
            model.InternalHandoffNotes
        );

        var result = await _workflowService.TransferComplaintAsync(input, User);

        if (!result.Success)
        {
            var ownedComplaint = await FindOwnedComplaintSafelyAsync(model.ComplaintId, departmentId);
            if (ownedComplaint == null)
            {
                TempData["ErrorMessage"] = result.ErrorMessage ?? "Transfer failed: Complaint is no longer assigned to your department.";
                return RedirectToAction(nameof(Queue));
            }

            ModelState.AddModelError(string.Empty, result.ErrorMessage ?? "Failed to transfer complaint.");
            return await RebuildTransferViewAsync(model, departmentId, ownedComplaint);
        }

        TempData["SuccessMessage"] =
            $"Complaint {result.Value!.PublicComplaintId} successfully transferred to {result.Value.AssignedDepartmentName}.";
        return RedirectToAction(nameof(Queue));
    }

    private bool IsComplaintOverdue(Complaint c, DateTime now)
    {
        if (_slaService != null)
        {
            return _slaService.IsAckOverdue(c, now) || _slaService.IsResolutionOverdue(c, now);
        }

        bool ackOverdue = (c.Status == ComplaintStatus.VerifiedAssigned ||
                           c.Status == ComplaintStatus.Transferred ||
                           c.Status == ComplaintStatus.Reopened)
                          && c.AckDeadlineUtc.HasValue && c.AckDeadlineUtc.Value <= now;
        bool resOverdue = (c.Status == ComplaintStatus.VerifiedAssigned ||
                           c.Status == ComplaintStatus.Transferred ||
                           c.Status == ComplaintStatus.Reopened ||
                           c.Status == ComplaintStatus.InProgress)
                          && !c.ResolutionSlaStoppedAtUtc.HasValue
                          && c.ResolutionSlaDeadlineUtc.HasValue && c.ResolutionSlaDeadlineUtc.Value <= now;
        return ackOverdue || resOverdue;
    }

    private async Task<DepartmentComplaintDetailViewModel> BuildDetailViewModelAsync(
        Complaint complaint,
        string departmentId,
        AddProgressUpdateViewModel? progressModel = null)
    {
        var timeline = await _context.ComplaintActions
            .Find(a => a.ComplaintId == complaint.Id)
            .SortBy(a => a.TimestampUtc)
            .ToListAsync();

        var evidenceItems = new List<EvidenceItemViewModel>();
        var hasValidResolutionEvidence = false;

        if (_evidenceService != null)
        {
            var evidenceResult = await _evidenceService.GetVisibleEvidenceForComplaintAsync(complaint.Id, User);
            if (evidenceResult.Success && evidenceResult.Value != null)
            {
                evidenceItems = evidenceResult.Value
                    .Select(e => EvidenceItemViewModel.FromEntity(e, includeStaffAttribution: true))
                    .ToList();
            }

            var resValidation = await _evidenceService.ValidateResolutionEvidenceExistsAsync(
                complaint.Id,
                departmentId,
                complaint.ReopenedAtUtc);
            hasValidResolutionEvidence = resValidation.HasValidResolutionEvidence;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var isAckOverdue = _slaService?.IsAckOverdue(complaint, now) ?? false;
        var isResOverdue = _slaService?.IsResolutionOverdue(complaint, now) ?? false;
        var delayRiskCard = await PredictiveDelayRiskUiHelper.BuildDelayRiskCardAsync(
            _predictiveService,
            complaint,
            evidenceItems,
            User);

        return new DepartmentComplaintDetailViewModel
        {
            Complaint = complaint,
            Timeline = timeline,
            ProgressModel = progressModel ?? new AddProgressUpdateViewModel
            {
                ComplaintId = complaint.Id,
                PublicComplaintId = complaint.PublicComplaintId
            },
            ResolutionModel = new SubmitResolutionViewModel
            {
                ComplaintId = complaint.Id,
                PublicComplaintId = complaint.PublicComplaintId
            },
            EvidenceItems = evidenceItems,
            EvidenceUploadModel = new DepartmentEvidenceUploadViewModel
            {
                ComplaintId = complaint.Id,
                PublicComplaintId = complaint.PublicComplaintId
            },
            HasValidResolutionEvidence = hasValidResolutionEvidence,
            IsAckOverdue = isAckOverdue,
            IsResolutionOverdue = isResOverdue,
            DelayRiskCard = delayRiskCard
        };
    }

    private async Task<Complaint?> FindOwnedComplaintSafelyAsync(string id, string departmentId)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var complaint = await _context.Complaints
            .Find(c => c.PublicComplaintId == id && c.AssignedDepartmentId == departmentId)
            .FirstOrDefaultAsync();

        if (complaint == null && ObjectId.TryParse(id, out _))
        {
            complaint = await _context.Complaints
                .Find(c => c.Id == id && c.AssignedDepartmentId == departmentId)
                .FirstOrDefaultAsync();
        }

        return complaint;
    }

    private async Task<List<SelectListItem>> GetDestinationDepartmentSelectListAsync(string excludedDepartmentId)
    {
        var departments = await _context.Departments
            .Find(d => d.IsActive && d.Id != excludedDepartmentId)
            .SortBy(d => d.Name)
            .ToListAsync();

        return departments.Select(d => new SelectListItem
        {
            Value = d.Id,
            Text = $"{d.Name} ({d.Code})"
        }).ToList();
    }

    private async Task<IActionResult> RebuildTransferViewAsync(
        TransferComplaintViewModel model,
        string departmentId,
        Complaint? preloadedComplaint = null)
    {
        var complaint = preloadedComplaint ?? await FindOwnedComplaintSafelyAsync(model.ComplaintId, departmentId);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to transfer it.";
            return RedirectToAction(nameof(Queue));
        }

        model.ComplaintId = complaint.Id;
        model.PublicComplaintId = complaint.PublicComplaintId;
        model.ComplaintTitle = complaint.Title;
        model.CategoryName = complaint.CategoryName;
        model.ApproximateArea = complaint.ApproximateArea;
        model.CurrentStatus = complaint.Status;
        model.CurrentDepartmentId = departmentId;
        model.CurrentDepartmentName = complaint.AssignedDepartmentName ?? User.FindFirstValue("DepartmentName") ?? "Current Department";
        model.AvailableDepartments = await GetDestinationDepartmentSelectListAsync(departmentId);

        return View("Transfer", model);
    }

    private async Task<IActionResult> BuildDetailViewWithErrorsAsync(string complaintId, AddProgressUpdateViewModel progressModel)
    {
        var departmentId = User.FindFirstValue("DepartmentId");
        if (string.IsNullOrEmpty(departmentId))
        {
            TempData["ErrorMessage"] = "Unauthorized: No department assignment found for your staff account.";
            return RedirectToAction("Index", "Home");
        }

        var complaint = await FindOwnedComplaintSafelyAsync(complaintId, departmentId);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to view it.";
            return RedirectToAction(nameof(Queue));
        }

        var viewModel = await BuildDetailViewModelAsync(complaint, departmentId, progressModel);
        return View("Details", viewModel);
    }
}
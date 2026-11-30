using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Controllers;

[Authorize(Roles = "DepartmentOfficer")]
public class DepartmentController : Controller
{
    private readonly GlassDeskDbContext _context;
    private readonly IComplaintWorkflowService _workflowService;
    private readonly ILogger<DepartmentController> _logger;

    public DepartmentController(
        GlassDeskDbContext context,
        IComplaintWorkflowService workflowService,
        ILogger<DepartmentController> logger)
    {
        _context = context;
        _workflowService = workflowService;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Queue(string? filter)
    {
        var departmentId = User.FindFirstValue("DepartmentId");
        var departmentName = User.FindFirstValue("DepartmentName") ?? "Department";

        if (string.IsNullOrEmpty(departmentId))
        {
            TempData["ErrorMessage"] = "Unauthorized: No department assignment found for your staff account.";
            return RedirectToAction("Index", "Home");
        }

        var statusList = filter?.ToLowerInvariant() switch
        {
            "verified" => new[] { ComplaintStatus.VerifiedAssigned },
            "progress" => new[] { ComplaintStatus.InProgress },
            _ => new[] { ComplaintStatus.VerifiedAssigned, ComplaintStatus.InProgress }
        };

        var filterDef = Builders<Complaint>.Filter.And(
            Builders<Complaint>.Filter.Eq(c => c.AssignedDepartmentId, departmentId),
            Builders<Complaint>.Filter.In(c => c.Status, statusList)
        );

        var complaints = await _context.Complaints
            .Find(filterDef)
            .SortByDescending(c => c.OfficialPriority)
            .ThenBy(c => c.CreatedAtUtc)
            .ToListAsync();

        var viewModel = new DepartmentQueueViewModel
        {
            DepartmentId = departmentId,
            DepartmentName = departmentName,
            Complaints = complaints,
            CurrentFilter = filter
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

        Complaint? complaint = null;

        // Route hardening: Primary query by PublicComplaintId
        complaint = await _context.Complaints
            .Find(c => c.PublicComplaintId == id && c.AssignedDepartmentId == departmentId)
            .FirstOrDefaultAsync();

        // Fallback: Query by internal ObjectId
        if (complaint == null && ObjectId.TryParse(id, out _))
        {
            complaint = await _context.Complaints
                .Find(c => c.Id == id && c.AssignedDepartmentId == departmentId)
                .FirstOrDefaultAsync();
        }

        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to view it.";
            return RedirectToAction(nameof(Queue));
        }

        var timeline = await _context.ComplaintActions
            .Find(a => a.ComplaintId == complaint.Id)
            .SortBy(a => a.TimestampUtc)
            .ToListAsync();

        var viewModel = new DepartmentComplaintDetailViewModel
        {
            Complaint = complaint,
            Timeline = timeline,
            ProgressModel = new AddProgressUpdateViewModel
            {
                ComplaintId = complaint.Id,
                PublicComplaintId = complaint.PublicComplaintId
            }
        };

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

    private async Task<IActionResult> BuildDetailViewWithErrorsAsync(string complaintId, AddProgressUpdateViewModel progressModel)
    {
        var departmentId = User.FindFirstValue("DepartmentId");
        Complaint? complaint = null;

        if (ObjectId.TryParse(complaintId, out _))
        {
            complaint = await _context.Complaints
                .Find(c => c.Id == complaintId && c.AssignedDepartmentId == departmentId)
                .FirstOrDefaultAsync();
        }
        if (complaint == null)
        {
            complaint = await _context.Complaints
                .Find(c => c.PublicComplaintId == complaintId && c.AssignedDepartmentId == departmentId)
                .FirstOrDefaultAsync();
        }

        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to view it.";
            return RedirectToAction(nameof(Queue));
        }

        var timeline = await _context.ComplaintActions
            .Find(a => a.ComplaintId == complaint.Id)
            .SortBy(a => a.TimestampUtc)
            .ToListAsync();

        var viewModel = new DepartmentComplaintDetailViewModel
        {
            Complaint = complaint,
            Timeline = timeline,
            ProgressModel = progressModel
        };

        return View("Details", viewModel);
    }
}

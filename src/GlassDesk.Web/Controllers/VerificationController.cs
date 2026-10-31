using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using MongoDB.Driver;

namespace GlassDesk.Web.Controllers;

[Authorize(Roles = "VerificationOfficer")]
public class VerificationController : Controller
{
    private readonly GlassDeskDbContext _context;
    private readonly IComplaintWorkflowService _workflowService;

    public VerificationController(GlassDeskDbContext context, IComplaintWorkflowService workflowService)
    {
        _context = context;
        _workflowService = workflowService;
    }

    [HttpGet]
    public async Task<IActionResult> Queue()
    {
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

        if (complaint.Status != ComplaintStatus.Submitted && complaint.Status != ComplaintStatus.UnderVerification)
        {
            TempData["ErrorMessage"] = $"Complaint {complaint.PublicComplaintId} is currently '{complaint.Status}' and cannot be processed in verification.";
            return RedirectToAction(nameof(Queue));
        }

        var suggestedDeptId = complaint.AssignedDepartmentId;
        if (string.IsNullOrEmpty(suggestedDeptId))
        {
            var category = await _context.Categories
                .Find(c => c.Id == complaint.CategoryId)
                .FirstOrDefaultAsync();
            suggestedDeptId = category?.DefaultDepartmentId ?? string.Empty;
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
            AssignedDepartmentId = suggestedDeptId,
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

        var input = new VerifyAndAssignInput(
            model.ComplaintId,
            model.AssignedDepartmentId,
            model.OfficialPriority,
            model.PriorityReason
        );

        var result = await _workflowService.VerifyAndAssignAsync(input, User);

        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.ErrorMessage;
            model.Departments = await GetDepartmentSelectListAsync();
            return View("Review", model);
        }

        TempData["SuccessMessage"] = $"Complaint {result.Value!.PublicComplaintId} has been verified and routed to {result.Value.AssignedDepartmentName}.";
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
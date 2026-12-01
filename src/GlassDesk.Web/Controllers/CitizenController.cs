using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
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

    public CitizenController(GlassDeskDbContext context, IComplaintWorkflowService workflowService)
    {
        _context = context;
        _workflowService = workflowService;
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

        TempData["SuccessMessage"] = $"Your complaint has been submitted successfully! Your Public Reference ID is: {result.Value!.PublicComplaintId}";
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

        Complaint? complaint = null;

        // 1. Primary Query: Query by PublicComplaintId (plain string lookup - zero ObjectId parsing)
        complaint = await _context.Complaints
            .Find(c => c.PublicComplaintId == id && c.CitizenId == citizenId)
            .FirstOrDefaultAsync();

        // 2. Fallback: Only query internal Id if id is a valid 24-digit hex ObjectId
        if (complaint == null && ObjectId.TryParse(id, out _))
        {
            complaint = await _context.Complaints
                .Find(c => c.Id == id && c.CitizenId == citizenId)
                .FirstOrDefaultAsync();
        }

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

        ViewBag.Timeline = publicTimeline;
        return View(complaint);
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
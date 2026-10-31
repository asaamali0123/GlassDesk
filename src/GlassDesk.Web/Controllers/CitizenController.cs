using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Models.ViewModels;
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
    private readonly ILogger<CitizenController> _logger;

    public CitizenController(GlassDeskDbContext context, ILogger<CitizenController> logger)
    {
        _context = context;
        _logger = logger;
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

        var citizenId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var citizenName = User.Identity?.Name ?? "Citizen";
        var citizenEmail = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;

        // Fetch selected category to get default department recommendation
        var category = await _context.Categories
            .Find(c => c.Id == model.CategoryId)
            .FirstOrDefaultAsync();

        if (category == null)
        {
            ModelState.AddModelError("CategoryId", "Selected category is invalid.");
            model.Categories = await GetCategorySelectListAsync();
            return View(model);
        }

        // Generate unique Public Complaint ID
        var publicId = PublicIdGenerator.Generate();

        var complaint = new Complaint
        {
            Id = ObjectId.GenerateNewId().ToString(),
            PublicComplaintId = publicId,
            CitizenId = citizenId,
            CitizenFullName = citizenName,
            CitizenEmail = citizenEmail,
            Title = model.Title.Trim(),
            Description = model.Description.Trim(),
            ApproximateArea = model.ApproximateArea.Trim(),
            CategoryId = category.Id,
            CategoryName = category.Name,
            CitizenUrgency = model.CitizenUrgency,
            Status = ComplaintStatus.Submitted,
            AssignedDepartmentId = category.DefaultDepartmentId,
            AssignedDepartmentName = category.DefaultDepartmentName,
            CreatedAtUtc = DateTime.UtcNow
        };

        // Create initial timeline event in ComplaintActions
        var initialAction = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = publicId,
            ActionType = "Submission",
            ActorId = citizenId,
            ActorName = citizenName,
            ActorRole = UserRole.Citizen,
            FromStatus = null,
            ToStatus = ComplaintStatus.Submitted,
            Reason = "Initial complaint filed by citizen.",
            PublicSummary = $"Complaint filed under category '{category.Name}'.",
            TimestampUtc = DateTime.UtcNow
        };

        // Persist to MongoDB
        await _context.Complaints.InsertOneAsync(complaint);
        await _context.ComplaintActions.InsertOneAsync(initialAction);

        _logger.LogInformation("Complaint {PublicId} submitted by Citizen {CitizenId}", publicId, citizenId);

        TempData["SuccessMessage"] = $"Your complaint has been submitted successfully! Your Public Reference ID is: {publicId}";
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

        // Server-side boundary check: Citizen can only view their own complaints
        var complaint = await _context.Complaints
            .Find(c => c.Id == id && c.CitizenId == citizenId)
            .FirstOrDefaultAsync();

        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint not found or you are not authorized to view it.";
            return RedirectToAction(nameof(MyComplaints));
        }

        // Fetch chronological timeline actions
        var actions = await _context.ComplaintActions
            .Find(a => a.ComplaintId == complaint.Id)
            .SortBy(a => a.TimestampUtc)
            .ToListAsync();

        ViewBag.Timeline = actions;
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
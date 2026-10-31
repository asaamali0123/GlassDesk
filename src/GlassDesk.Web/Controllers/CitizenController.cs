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
    private const int MaxPublicIdGenerationAttempts = 5;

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
            .Find(c => c.Id == model.CategoryId && c.IsActive)
            .FirstOrDefaultAsync();

        if (category == null)
        {
            ModelState.AddModelError("CategoryId", "Selected category is invalid or inactive.");
            model.Categories = await GetCategorySelectListAsync();
            return View(model);
        }

        var complaint = new Complaint
        {
            Id = ObjectId.GenerateNewId().ToString(),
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
            PublicSummary = $"Complaint filed under category '{category.Name}'.",
            TimestampUtc = DateTime.UtcNow
        };

        // Collision-Safe Persistence Loop (handles MongoDB E11000 duplicate key index collisions)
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
                await _context.ComplaintActions.InsertOneAsync(initialAction);
                inserted = true;
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                _logger.LogWarning("Public Complaint ID collision detected for {PublicId} on attempt {Attempt}. Retrying with new ID...", candidatePublicId, attempts);

                // Clean up potential orphan complaint document if failure was on actions collection
                await _context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
                complaint.Id = ObjectId.GenerateNewId().ToString();
                initialAction.Id = ObjectId.GenerateNewId().ToString();
                initialAction.ComplaintId = complaint.Id;
            }
        }

        if (!inserted)
        {
            _logger.LogError("Failed to generate a unique Public Complaint ID after {MaxAttempts} attempts.", MaxPublicIdGenerationAttempts);
            ModelState.AddModelError(string.Empty, "System was unable to generate a unique reference ticket. Please submit again.");
            model.Categories = await GetCategorySelectListAsync();
            return View(model);
        }

        _logger.LogInformation("Complaint {PublicId} successfully submitted by Citizen {CitizenId}", complaint.PublicComplaintId, citizenId);

        TempData["SuccessMessage"] = $"Your complaint has been submitted successfully! Your Public Reference ID is: {complaint.PublicComplaintId}";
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
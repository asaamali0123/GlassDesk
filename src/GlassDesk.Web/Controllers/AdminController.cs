using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using MongoDB.Driver;

namespace GlassDesk.Web.Controllers;

[Authorize(Roles = "Administrator")]
public class AdminController : Controller
{
    private readonly GlassDeskDbContext _context;
    private readonly IAdminStaffService _staffService;
    private readonly ISlaService _slaService;
    private readonly ISystemAuditService _auditService;

    public AdminController(
        GlassDeskDbContext context,
        IAdminStaffService staffService,
        ISlaService slaService,
        ISystemAuditService auditService)
    {
        _context = context;
        _staffService = staffService;
        _slaService = slaService;
        _auditService = auditService;
    }

    [HttpGet]
    public async Task<IActionResult> Staff()
    {
        var staffUsers = await _staffService.GetStaffAccountsAsync();
        var model = new AdminStaffIndexViewModel
        {
            StaffAccounts = staffUsers.Select(u => new AdminStaffListItemViewModel
            {
                Id = u.Id,
                FullName = u.FullName,
                Email = u.Email,
                Role = u.Role,
                DepartmentName = u.DepartmentName,
                IsActive = u.IsActive,
                CreatedAtUtc = u.CreatedAtUtc
            }).ToList()
        };
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> CreateStaff()
    {
        var model = new CreateStaffViewModel
        {
            RoleOptions = GetStaffRoleOptions(),
            DepartmentOptions = await GetActiveDepartmentOptionsAsync()
        };
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateStaff(CreateStaffViewModel model)
    {
        if (!ModelState.IsValid)
        {
            model.RoleOptions = GetStaffRoleOptions();
            model.DepartmentOptions = await GetActiveDepartmentOptionsAsync();
            return View(model);
        }

        var result = await _staffService.CreateStaffAsync(
            new CreateStaffInput(model.FullName, model.Email, model.Password, model.Role, model.DepartmentId),
            User);

        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.ErrorMessage ?? "Could not create staff account.");
            model.RoleOptions = GetStaffRoleOptions();
            model.DepartmentOptions = await GetActiveDepartmentOptionsAsync();
            return View(model);
        }

        TempData["SuccessMessage"] = $"Staff account '{result.Value!.Email}' created with role {result.Value.Role}.";
        return RedirectToAction(nameof(Staff));
    }

    [HttpGet]
    public async Task<IActionResult> EditStaff(string id)
    {
        var staff = await _staffService.GetStaffByIdAsync(id);
        if (staff == null)
        {
            TempData["ErrorMessage"] = "Staff account was not found.";
            return RedirectToAction(nameof(Staff));
        }

        var model = new EditStaffViewModel
        {
            UserId = staff.Id,
            Email = staff.Email,
            IsActive = staff.IsActive,
            FullName = staff.FullName,
            Role = staff.Role,
            DepartmentId = staff.DepartmentId,
            RoleOptions = GetStaffRoleOptions(),
            DepartmentOptions = await GetActiveDepartmentOptionsAsync()
        };
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditStaff(EditStaffViewModel model)
    {
        if (!ModelState.IsValid)
        {
            model.RoleOptions = GetStaffRoleOptions();
            model.DepartmentOptions = await GetActiveDepartmentOptionsAsync();
            return View(model);
        }

        var result = await _staffService.UpdateStaffRoleAndDepartmentAsync(
            new UpdateStaffInput(model.UserId, model.FullName, model.Role, model.DepartmentId),
            User);

        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.ErrorMessage ?? "Could not update staff account.");
            model.RoleOptions = GetStaffRoleOptions();
            model.DepartmentOptions = await GetActiveDepartmentOptionsAsync();
            return View(model);
        }

        TempData["SuccessMessage"] = $"Staff account '{result.Value!.Email}' updated successfully.";
        return RedirectToAction(nameof(Staff));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleStaffActive(string id, bool activate)
    {
        var result = await _staffService.SetStaffActiveStatusAsync(id, activate, User);
        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Could not change account status.";
        }
        else
        {
            TempData["SuccessMessage"] = activate
                ? $"Account '{result.Value!.Email}' has been activated."
                : $"Account '{result.Value!.Email}' has been deactivated and active sessions invalidated.";
        }

        return RedirectToAction(nameof(Staff));
    }

    [HttpGet]
    public async Task<IActionResult> SlaSettings()
    {
        var policy = await _slaService.GetActivePolicyAsync();
        var model = new AdminSlaSettingsViewModel
        {
            Version = policy.Version,
            UpdatedAtUtc = policy.UpdatedAtUtc,
            UpdatedByName = policy.UpdatedByName,
            CriticalAckHours = policy.CriticalAckHours,
            CriticalResolutionHours = policy.CriticalResolutionHours,
            HighAckHours = policy.HighAckHours,
            HighResolutionHours = policy.HighResolutionHours,
            NormalAckHours = policy.NormalAckHours,
            NormalResolutionHours = policy.NormalResolutionHours,
            LowAckHours = policy.LowAckHours,
            LowResolutionHours = policy.LowResolutionHours
        };

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SlaSettings(AdminSlaSettingsViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var result = await _slaService.UpdatePolicyAsync(
            new UpdateSlaSettingsInput(
                model.CriticalAckHours,
                model.CriticalResolutionHours,
                model.HighAckHours,
                model.HighResolutionHours,
                model.NormalAckHours,
                model.NormalResolutionHours,
                model.LowAckHours,
                model.LowResolutionHours),
            User);

        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.ErrorMessage ?? "Failed to update SLA settings.");
            return View(model);
        }

        TempData["SuccessMessage"] = $"SLA targets updated (Policy v{result.Value!.Version}) and recorded in System Audit Logs.";
        return RedirectToAction(nameof(SlaSettings));
    }

    [HttpGet]
    public async Task<IActionResult> AuditLogs()
    {
        var logs = await _auditService.GetRecentLogsAsync(100);
        return View(new AdminAuditLogsViewModel { Logs = logs });
    }

    private static List<SelectListItem> GetStaffRoleOptions() => new()
    {
        new SelectListItem { Value = ((int)UserRole.VerificationOfficer).ToString(), Text = "Verification Officer" },
        new SelectListItem { Value = ((int)UserRole.DepartmentOfficer).ToString(), Text = "Department Officer" },
        new SelectListItem { Value = ((int)UserRole.Supervisor).ToString(), Text = "Supervisor" },
        new SelectListItem { Value = ((int)UserRole.Administrator).ToString(), Text = "Administrator" }
    };

    private async Task<List<SelectListItem>> GetActiveDepartmentOptionsAsync()
    {
        var depts = await _context.Departments
            .Find(d => d.IsActive)
            .SortBy(d => d.Name)
            .ToListAsync();

        return depts.Select(d => new SelectListItem
        {
            Value = d.Id,
            Text = $"{d.Name} ({d.Code})"
        }).ToList();
    }
}
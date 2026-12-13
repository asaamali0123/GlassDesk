using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using MongoDB.Driver;

namespace GlassDesk.Web.Controllers;

[Authorize(Roles = "Administrator,Supervisor,DepartmentOfficer")]
public class ReportsController : Controller
{
    private readonly GlassDeskDbContext _context;
    private readonly IReportService _reportService;

    public ReportsController(GlassDeskDbContext context, IReportService reportService)
    {
        _context = context;
        _reportService = reportService;
    }

    [HttpGet]
    public async Task<IActionResult> Index(DateTime? fromDate, DateTime? toDate, string? departmentId)
    {
        var canFilterAll = User.IsInRole(UserRole.Administrator.ToString()) || User.IsInRole(UserRole.Supervisor.ToString());
        var filter = new ReportFilterInput(
            FromDateUtc: fromDate?.Date,
            ToDateUtc: toDate?.Date,
            DepartmentId: canFilterAll ? departmentId : null);

        var result = await _reportService.GenerateOperationalReportAsync(filter, User);

        var viewModel = new OperationalReportPageViewModel
        {
            FromDate = fromDate?.Date,
            ToDate = toDate?.Date,
            SelectedDepartmentId = canFilterAll ? departmentId : null,
            CanFilterAllDepartments = canFilterAll,
            DepartmentOptions = canFilterAll ? await GetDepartmentOptionsAsync() : new List<SelectListItem>(),
            Report = result.Success ? result.Value : null,
            ErrorMessage = result.Success ? null : result.ErrorMessage
        };

        return View(viewModel);
    }

    [HttpGet]
    public async Task<IActionResult> ExportCsv(DateTime? fromDate, DateTime? toDate, string? departmentId)
    {
        var canFilterAll = User.IsInRole(UserRole.Administrator.ToString()) || User.IsInRole(UserRole.Supervisor.ToString());
        var filter = new ReportFilterInput(
            FromDateUtc: fromDate?.Date,
            ToDateUtc: toDate?.Date,
            DepartmentId: canFilterAll ? departmentId : null);

        var result = await _reportService.ExportOperationalReportCsvAsync(filter, User);
        if (!result.Success || result.Value == null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Could not export report.";
            return RedirectToAction(nameof(Index), new { fromDate, toDate, departmentId });
        }

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.Value.ContentBytes, result.Value.ContentType, result.Value.FileName);
    }

    private async Task<List<SelectListItem>> GetDepartmentOptionsAsync()
    {
        var departments = await _context.Departments
            .Find(_ => true)
            .SortBy(d => d.Name)
            .ToListAsync();

        return departments.Select(d => new SelectListItem
        {
            Value = d.Id,
            Text = $"{d.Name} ({d.Code})"
        }).ToList();
    }
}
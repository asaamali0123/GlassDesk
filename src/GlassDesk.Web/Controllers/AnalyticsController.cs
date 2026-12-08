using System.Security.Claims;
using System.Text;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using MongoDB.Driver;

namespace GlassDesk.Web.Controllers;

[Authorize(Roles = "Administrator,Supervisor,DepartmentOfficer")]
public class AnalyticsController : Controller
{
    private readonly IAnalyticsOrchestrationService _orchestrationService;
    private readonly GlassDeskDbContext _context;
    private readonly ILogger<AnalyticsController> _logger;

    public AnalyticsController(
        IAnalyticsOrchestrationService orchestrationService,
        GlassDeskDbContext context,
        ILogger<AnalyticsController> logger)
    {
        _orchestrationService = orchestrationService;
        _context = context;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        string? dataset,
        DateTime? fromDate,
        DateTime? toDate,
        string? departmentId)
    {
        if (User.IsInRole(UserRole.DepartmentOfficer.ToString()))
        {
            return RedirectToAction(nameof(Department));
        }

        var isAdmin = User.IsInRole(UserRole.Administrator.ToString());
        var isSupervisor = User.IsInRole(UserRole.Supervisor.ToString());

        var effectiveDataset = (isAdmin && string.Equals(dataset, "synthetic", StringComparison.OrdinalIgnoreCase))
            ? "synthetic"
            : "real";

        var query = new IdsAnalyticsQueryRequest(
            Dataset: effectiveDataset,
            FromUtc: NormalizeFromUtc(fromDate),
            ToUtc: NormalizeToUtcInclusive(toDate),
            DepartmentId: departmentId,
            MinSampleThreshold: 5
        );

        var result = await _orchestrationService.GetRoleAuthorizedReportAsync(query, User);

        var viewModel = new AnalyticsDashboardViewModel
        {
            Dataset = effectiveDataset,
            FromDate = fromDate?.Date,
            ToDate = toDate?.Date,
            SelectedDepartmentId = departmentId,
            CanSelectDataset = isAdmin,
            CanFilterAllDepartments = true,
            IsAdmin = isAdmin,
            IsSupervisor = isSupervisor,
            DepartmentOptions = await GetDepartmentOptionsAsync(),
            Report = result.Success ? result.Value : null,
            ErrorMessage = result.Success ? null : result.ErrorMessage,
            IsServiceOffline = !result.Success && result.ErrorMessage != null &&
                               result.ErrorMessage.Contains("Service Unavailable", StringComparison.OrdinalIgnoreCase)
        };

        return View(viewModel);
    }

    [HttpGet]
    public async Task<IActionResult> Department(DateTime? fromDate, DateTime? toDate)
    {
        var officerDeptId = User.FindFirstValue("DepartmentId");
        var officerDeptName = User.FindFirstValue("DepartmentName") ?? "Department";

        if (string.IsNullOrWhiteSpace(officerDeptId))
        {
            TempData["ErrorMessage"] = "Unauthorized: No department assignment found for your staff account.";
            return RedirectToAction("Index", "Home");
        }

        var query = new IdsAnalyticsQueryRequest(
            Dataset: "real",
            FromUtc: NormalizeFromUtc(fromDate),
            ToUtc: NormalizeToUtcInclusive(toDate),
            DepartmentId: officerDeptId,
            MinSampleThreshold: 5
        );

        var result = await _orchestrationService.GetRoleAuthorizedReportAsync(query, User);

        var viewModel = new AnalyticsDashboardViewModel
        {
            Dataset = "real",
            FromDate = fromDate?.Date,
            ToDate = toDate?.Date,
            SelectedDepartmentId = officerDeptId,
            CanSelectDataset = false,
            CanFilterAllDepartments = false,
            IsDepartmentOfficer = true,
            UserDepartmentName = officerDeptName,
            Report = result.Success ? result.Value : null,
            ErrorMessage = result.Success ? null : result.ErrorMessage,
            IsServiceOffline = !result.Success && result.ErrorMessage != null &&
                               result.ErrorMessage.Contains("Service Unavailable", StringComparison.OrdinalIgnoreCase)
        };

        return View(viewModel);
    }

    [HttpGet]
    public async Task<IActionResult> PrintReport(
        string? dataset,
        DateTime? fromDate,
        DateTime? toDate,
        string? departmentId)
    {
        var isAdmin = User.IsInRole(UserRole.Administrator.ToString());
        var isDeptOfficer = User.IsInRole(UserRole.DepartmentOfficer.ToString());
        var officerDeptId = isDeptOfficer ? User.FindFirstValue("DepartmentId") : departmentId;
        var officerDeptName = User.FindFirstValue("DepartmentName") ?? "Department";

        if (isDeptOfficer && string.IsNullOrWhiteSpace(officerDeptId))
        {
            TempData["ErrorMessage"] = "Unauthorized: No department assignment found for your staff account.";
            return RedirectToAction("Index", "Home");
        }

        var effectiveDataset = (isAdmin && string.Equals(dataset, "synthetic", StringComparison.OrdinalIgnoreCase))
            ? "synthetic"
            : "real";

        var query = new IdsAnalyticsQueryRequest(
            Dataset: effectiveDataset,
            FromUtc: NormalizeFromUtc(fromDate),
            ToUtc: NormalizeToUtcInclusive(toDate),
            DepartmentId: officerDeptId,
            MinSampleThreshold: 5
        );

        var result = await _orchestrationService.GetRoleAuthorizedReportAsync(query, User);

        var viewModel = new AnalyticsDashboardViewModel
        {
            Dataset = effectiveDataset,
            FromDate = fromDate?.Date,
            ToDate = toDate?.Date,
            SelectedDepartmentId = officerDeptId,
            CanSelectDataset = isAdmin,
            CanFilterAllDepartments = !isDeptOfficer,
            IsAdmin = isAdmin,
            IsSupervisor = User.IsInRole(UserRole.Supervisor.ToString()),
            IsDepartmentOfficer = isDeptOfficer,
            UserDepartmentName = officerDeptName,
            Report = result.Success ? result.Value : null,
            ErrorMessage = result.Success ? null : result.ErrorMessage
        };

        return View(viewModel);
    }

    [HttpGet]
    public async Task<IActionResult> ExportCsv(
        string? dataset,
        DateTime? fromDate,
        DateTime? toDate,
        string? departmentId)
    {
        var isAdmin = User.IsInRole(UserRole.Administrator.ToString());
        var isDeptOfficer = User.IsInRole(UserRole.DepartmentOfficer.ToString());
        var officerDeptId = isDeptOfficer ? User.FindFirstValue("DepartmentId") : departmentId;

        if (isDeptOfficer && string.IsNullOrWhiteSpace(officerDeptId))
        {
            TempData["ErrorMessage"] = "Unauthorized: No department assignment found for your staff account.";
            return RedirectToAction("Index", "Home");
        }

        var effectiveDataset = (isAdmin && string.Equals(dataset, "synthetic", StringComparison.OrdinalIgnoreCase))
            ? "synthetic"
            : "real";

        var query = new IdsAnalyticsQueryRequest(
            Dataset: effectiveDataset,
            FromUtc: NormalizeFromUtc(fromDate),
            ToUtc: NormalizeToUtcInclusive(toDate),
            DepartmentId: officerDeptId,
            MinSampleThreshold: 5
        );

        var result = await _orchestrationService.GetRoleAuthorizedReportAsync(query, User);
        if (!result.Success || result.Value == null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Could not export analytics CSV.";
            return RedirectToAction(isDeptOfficer ? nameof(Department) : nameof(Index),
                new { dataset = effectiveDataset, fromDate, toDate, departmentId = officerDeptId });
        }

        var r = result.Value;
        var sb = new StringBuilder();
        sb.AppendLine("Section,Name,WeightOrCode,ValueOrTotal,NormalizedOrConfirmed,SampleOrActive,CoverageOrOverdue");

        sb.AppendLine(CsvRow(
            "Provenance",
            r.SourceDataset,
            r.IsSynthetic ? "SYNTHETIC" : "REAL",
            r.TotalRecordsEvaluated,
            r.AsOfUtc.ToString("O"),
            $"MinSample={r.MinSampleThreshold}",
            isAdmin && r.OverallCompositeScore != null
                ? $"Composite={(r.OverallCompositeScore.Score.HasValue ? r.OverallCompositeScore.Score.Value.ToString("F2") : r.OverallCompositeScore.StatusLabel)}"
                : "Restricted"));

        var inds = r.OverallIndicators;
        var indList = new[]
        {
            inds.ResolutionRate,
            inds.OnTimeResolutionRate,
            inds.ResolutionTime,
            inds.OverduePercentage,
            inds.ReopeningRate,
            inds.CitizenSatisfaction,
            inds.WorkloadManagement
        };

        foreach (var ind in indList)
        {
            sb.AppendLine(CsvRow(
                "Indicator",
                ind.Label,
                $"{ind.WeightPct}%",
                ind.DisplayValue,
                isAdmin && ind.NormalizedScore.HasValue ? ind.NormalizedScore.Value.ToString("F1") : (isAdmin ? "N/A" : "Admin-Only"),
                ind.SampleCount,
                ind.IsSufficient ? "Sufficient" : $"Insufficient (n<{ind.MinSampleThreshold})"));
        }

        foreach (var dept in r.Departments)
        {
            sb.AppendLine(CsvRow(
                "Department",
                dept.DepartmentName,
                dept.DepartmentCode,
                dept.TotalComplaints,
                dept.ConfirmedOrUpheldCount,
                dept.ActiveAssignedCount,
                isAdmin && dept.CompositeScore?.Score.HasValue == true
                    ? dept.CompositeScore.Score.Value.ToString("F2")
                    : (isAdmin ? "Insufficient" : "N/A")));
        }

        foreach (var m in r.MonthlyTrends)
        {
            sb.AppendLine(CsvRow(
                "MonthlyTrend",
                m.PeriodLabel,
                "Monthly",
                m.TotalReceived,
                m.ConfirmedOrUpheldCount,
                m.ActiveOpenCount,
                m.ResolutionRatePct.HasValue ? $"{m.ResolutionRatePct.Value:F1}%" : "N/A"));
        }

        foreach (var q in r.QuarterlyTrends)
        {
            sb.AppendLine(CsvRow(
                "QuarterlyTrend",
                q.PeriodLabel,
                "Quarterly",
                q.TotalReceived,
                q.ConfirmedOrUpheldCount,
                q.ActiveOpenCount,
                q.ResolutionRatePct.HasValue ? $"{q.ResolutionRatePct.Value:F1}%" : "N/A"));
        }

        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        var fileName = $"glassdesk-ids-analytics-{effectiveDataset}-{stamp}.csv";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", fileName);
    }

    private static DateTime? NormalizeFromUtc(DateTime? fromDate)
    {
        return fromDate.HasValue
            ? DateTime.SpecifyKind(fromDate.Value.Date, DateTimeKind.Utc)
            : null;
    }

    private static DateTime? NormalizeToUtcInclusive(DateTime? toDate)
    {
        return toDate.HasValue
            ? DateTime.SpecifyKind(toDate.Value.Date.AddDays(1).AddTicks(-1), DateTimeKind.Utc)
            : null;
    }

    private static string CsvRow(params object?[] cells)
    {
        return string.Join(",", cells.Select(c => ReportService.SanitizeCsvCell(c?.ToString())));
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
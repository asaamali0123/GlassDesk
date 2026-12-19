using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Caching.Memory;
using MongoDB.Driver;

namespace GlassDesk.Web.Controllers;

[Authorize(Roles = "Administrator,Supervisor,DepartmentOfficer")]
public class PredictionsController : Controller
{
    private const string RealSyncFingerprintCacheKey = "ids_real_sync_fingerprint";

    private static readonly ComplaintStatus[] ActivePreResolutionStatuses =
    {
        ComplaintStatus.VerifiedAssigned,
        ComplaintStatus.Transferred,
        ComplaintStatus.InProgress,
        ComplaintStatus.Reopened
    };

    private readonly IPredictiveAnalyticsService _predictiveService;
    private readonly GlassDeskDbContext _context;
    private readonly ILogger<PredictionsController> _logger;
    private readonly IIdsAnalyticsClient? _idsAnalyticsClient;
    private readonly IMemoryCache? _memoryCache;

    public PredictionsController(
        IPredictiveAnalyticsService predictiveService,
        GlassDeskDbContext context,
        ILogger<PredictionsController> logger,
        IIdsAnalyticsClient? idsAnalyticsClient = null,
        IMemoryCache? memoryCache = null)
    {
        _predictiveService = predictiveService;
        _context = context;
        _logger = logger;
        _idsAnalyticsClient = idsAnalyticsClient;
        _memoryCache = memoryCache;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        string? dataset = null,
        int horizonDays = 30,
        int horizonPeriods = 3,
        int horizonWeeks = 4,
        int topK = 5,
        string? departmentId = null,
        string? categoryId = null,
        CancellationToken cancellationToken = default)
    {
        if (User.IsInRole(UserRole.DepartmentOfficer.ToString()))
        {
            return RedirectToAction(nameof(Department), new
            {
                horizonDays,
                horizonPeriods,
                categoryId
            });
        }

        var isAdmin = User.IsInRole(UserRole.Administrator.ToString());
        var isSupervisor = User.IsInRole(UserRole.Supervisor.ToString());
        var effectiveDataset = (isAdmin && string.Equals(dataset?.Trim(), "synthetic", StringComparison.OrdinalIgnoreCase))
            ? "synthetic"
            : "real";

        if (effectiveDataset == "real")
        {
            await EnsureRealDataSyncedAsync(cancellationToken);
        }

        var clampedDays = Math.Clamp(horizonDays, 1, 90);
        var clampedPeriods = Math.Clamp(horizonPeriods, 1, 6);
        var clampedWeeks = Math.Clamp(horizonWeeks, 1, 8);
        var clampedTopK = Math.Clamp(topK, 1, 10);

        var refData = await LoadReferenceContextAsync(departmentId, categoryId, effectiveDataset, cancellationToken);

        var (activeComplaints, evCounts) = await LoadActiveQueueAsync(refData.SelectedMongoDepartmentId, cancellationToken);

        var demandTask = _predictiveService.GetDemandForecastAsync(
            clampedDays, effectiveDataset, refData.ApiDepartmentId, refData.ApiCategoryId, User, cancellationToken);
        var perfTask = _predictiveService.GetDepartmentPerformanceForecastAsync(
            clampedPeriods, effectiveDataset, refData.ApiDepartmentId, User, cancellationToken);
        var hotspotTask = _predictiveService.GetHotspotForecastAsync(
            clampedWeeks, clampedTopK, effectiveDataset, refData.ApiCategoryId, User, cancellationToken, refData.ApiDepartmentId);
        var delayTask = _predictiveService.EvaluateActiveQueueDelayRiskAsync(
            activeComplaints, evCounts, effectiveDataset, User, 20, refData.SyntheticDepartmentIdMap, cancellationToken);

        await Task.WhenAll(demandTask, perfTask, hotspotTask, delayTask);

        var demandResult = demandTask.Result;
        var perfResult = perfTask.Result;
        var hotspotResult = hotspotTask.Result;
        var delayResult = delayTask.Result;

        var isOffline = IsOfflineError(demandResult.ErrorMessage) &&
                        IsOfflineError(perfResult.ErrorMessage) &&
                        IsOfflineError(hotspotResult.ErrorMessage) &&
                        (delayResult.Success || IsOfflineError(delayResult.ErrorMessage));

        var viewModel = new PredictiveDashboardViewModel
        {
            Dataset = effectiveDataset,
            HorizonDays = clampedDays,
            HorizonPeriods = clampedPeriods,
            HorizonWeeks = clampedWeeks,
            TopK = clampedTopK,
            SelectedDepartmentId = refData.SelectedMongoDepartmentId,
            SelectedDepartmentName = refData.SelectedDepartmentDisplayName,
            SelectedCategoryId = string.IsNullOrWhiteSpace(categoryId) ? null : categoryId.Trim(),
            CanSelectDataset = isAdmin,
            CanFilterAllDepartments = true,
            CanViewHotspots = true,
            IsAdmin = isAdmin,
            IsSupervisor = isSupervisor,
            DepartmentOptions = refData.DepartmentOptions,
            CategoryOptions = refData.CategoryOptions,
            DemandForecast = demandResult.Success ? demandResult.Value : null,
            DepartmentPerformance = perfResult.Success ? perfResult.Value : null,
            HotspotForecast = hotspotResult.Success ? hotspotResult.Value : null,
            DelayRiskOverview = delayResult.Success ? delayResult.Value : null,
            DemandErrorMessage = demandResult.Success ? null : demandResult.ErrorMessage,
            PerformanceErrorMessage = perfResult.Success ? null : perfResult.ErrorMessage,
            HotspotErrorMessage = hotspotResult.Success ? null : hotspotResult.ErrorMessage,
            DelayRiskErrorMessage = delayResult.Success ? null : delayResult.ErrorMessage,
            IsServiceOffline = isOffline
        };

        return View(viewModel);
    }

    [HttpGet]
    public async Task<IActionResult> Department(
        int horizonDays = 30,
        int horizonPeriods = 3,
        string? departmentId = null,
        string? categoryId = null,
        CancellationToken cancellationToken = default)
    {
        var isDeptOfficer = User.IsInRole(UserRole.DepartmentOfficer.ToString());
        var officerDeptId = User.FindFirstValue("DepartmentId")?.Trim();
        var officerDeptName = User.FindFirstValue("DepartmentName") ?? "Department";

        string effectiveDeptId;
        if (isDeptOfficer)
        {
            if (string.IsNullOrWhiteSpace(officerDeptId))
            {
                TempData["ErrorMessage"] = "Unauthorized: No department assignment found for your staff account.";
                return RedirectToAction("Index", "Home");
            }

            if (!string.IsNullOrWhiteSpace(departmentId) &&
                !string.Equals(departmentId.Trim(), officerDeptId, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("DepartmentOfficer attempted to access predictions for another department.");
                return Forbid();
            }

            effectiveDeptId = officerDeptId;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(departmentId))
            {
                return RedirectToAction(nameof(Index));
            }
            effectiveDeptId = departmentId.Trim();
        }

        await EnsureRealDataSyncedAsync(cancellationToken);

        var clampedDays = Math.Clamp(horizonDays, 1, 90);
        var clampedPeriods = Math.Clamp(horizonPeriods, 1, 6);

        var refData = await LoadReferenceContextAsync(effectiveDeptId, categoryId, "real", cancellationToken);
        var (activeComplaints, evCounts) = await LoadActiveQueueAsync(effectiveDeptId, cancellationToken);

        var demandTask = _predictiveService.GetDemandForecastAsync(
            clampedDays, "real", refData.ApiDepartmentId ?? effectiveDeptId, refData.ApiCategoryId, User, cancellationToken);
        var perfTask = _predictiveService.GetDepartmentPerformanceForecastAsync(
            clampedPeriods, "real", refData.ApiDepartmentId ?? effectiveDeptId, User, cancellationToken);
        var delayTask = _predictiveService.EvaluateActiveQueueDelayRiskAsync(
            activeComplaints, evCounts, "real", User, 20, null, cancellationToken);

        await Task.WhenAll(demandTask, perfTask, delayTask);

        var demandResult = demandTask.Result;
        var perfResult = perfTask.Result;
        var delayResult = delayTask.Result;

        var isOffline = IsOfflineError(demandResult.ErrorMessage) &&
                        IsOfflineError(perfResult.ErrorMessage) &&
                        (delayResult.Success || IsOfflineError(delayResult.ErrorMessage));

        var deptLabel = !string.IsNullOrWhiteSpace(refData.SelectedDepartmentDisplayName) &&
                        refData.SelectedDepartmentDisplayName != "All 5 Departments"
            ? refData.SelectedDepartmentDisplayName
            : officerDeptName;

        var viewModel = new PredictiveDashboardViewModel
        {
            Dataset = "real",
            HorizonDays = clampedDays,
            HorizonPeriods = clampedPeriods,
            SelectedDepartmentId = effectiveDeptId,
            SelectedDepartmentName = deptLabel,
            SelectedCategoryId = string.IsNullOrWhiteSpace(categoryId) ? null : categoryId.Trim(),
            CanSelectDataset = false,
            CanFilterAllDepartments = false,
            CanViewHotspots = false,
            IsDepartmentOfficer = isDeptOfficer,
            IsAdmin = User.IsInRole(UserRole.Administrator.ToString()),
            IsSupervisor = User.IsInRole(UserRole.Supervisor.ToString()),
            UserDepartmentName = officerDeptName,
            CategoryOptions = refData.CategoryOptions,
            DemandForecast = demandResult.Success ? demandResult.Value : null,
            DepartmentPerformance = perfResult.Success ? perfResult.Value : null,
            DelayRiskOverview = delayResult.Success ? delayResult.Value : null,
            DemandErrorMessage = demandResult.Success ? null : demandResult.ErrorMessage,
            PerformanceErrorMessage = perfResult.Success ? null : perfResult.ErrorMessage,
            DelayRiskErrorMessage = delayResult.Success ? null : delayResult.ErrorMessage,
            IsServiceOffline = isOffline
        };

        return View(viewModel);
    }

    private async Task EnsureRealDataSyncedAsync(CancellationToken cancellationToken)
    {
        if (_idsAnalyticsClient == null)
        {
            return;
        }

        try
        {
            var count = await _context.Complaints.CountDocumentsAsync(_ => true, cancellationToken: cancellationToken);
            var latestUpdated = await _context.Complaints
                .Find(_ => true)
                .SortByDescending(c => c.UpdatedAtUtc)
                .Project(c => c.UpdatedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);
            var latestCreated = await _context.Complaints
                .Find(_ => true)
                .SortByDescending(c => c.CreatedAtUtc)
                .Project(c => c.CreatedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);

            var feedbackCount = await _context.ComplaintFeedbacks.CountDocumentsAsync(_ => true, cancellationToken: cancellationToken);
            var fingerprint = $"{count}:{feedbackCount}:{latestUpdated?.Ticks ?? 0}:{latestCreated.Ticks}";

            if (_memoryCache != null &&
                _memoryCache.TryGetValue(RealSyncFingerprintCacheKey, out string? cachedFingerprint) &&
                string.Equals(cachedFingerprint, fingerprint, StringComparison.Ordinal))
            {
                return;
            }

            var syncResult = await _idsAnalyticsClient.SyncRealDatasetAsync(cancellationToken);
            if (syncResult.Success)
            {
                _memoryCache?.Set(RealSyncFingerprintCacheKey, fingerprint, TimeSpan.FromHours(6));
            }
            else
            {
                _logger.LogWarning("Auto-sync real data from PredictionsController failed: {Error}", syncResult.ErrorMessage);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not verify/sync real predictive snapshot fingerprint.");
        }
    }

    private async Task<ReferenceContextData> LoadReferenceContextAsync(
        string? rawDepartmentId,
        string? rawCategoryId,
        string effectiveDataset,
        CancellationToken cancellationToken)
    {
        var reqDept = string.IsNullOrWhiteSpace(rawDepartmentId) ? null : rawDepartmentId.Trim();
        var reqCat = string.IsNullOrWhiteSpace(rawCategoryId) ? null : rawCategoryId.Trim();

        try
        {
            var depts = await _context.Departments
                .Find(d => d.IsActive)
                .SortBy(d => d.Name)
                .ToListAsync(cancellationToken);

            var synDeptMap = depts
                .Where(d => !string.IsNullOrWhiteSpace(d.Id) && !string.IsNullOrWhiteSpace(d.Code))
                .ToDictionary(d => d.Id, d => $"syn_dept_{d.Code.ToLowerInvariant()}", StringComparer.OrdinalIgnoreCase);

            var selectedDept = reqDept == null
                ? null
                : depts.FirstOrDefault(d =>
                    string.Equals(d.Id, reqDept, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(d.Code, reqDept, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals($"syn_dept_{d.Code}", reqDept, StringComparison.OrdinalIgnoreCase));

            var effectiveMongoDeptId = selectedDept?.Id ?? reqDept;

            var catFilter = string.IsNullOrWhiteSpace(effectiveMongoDeptId)
                ? Builders<Category>.Filter.Eq(c => c.IsActive, true)
                : Builders<Category>.Filter.And(
                    Builders<Category>.Filter.Eq(c => c.IsActive, true),
                    Builders<Category>.Filter.Eq(c => c.DefaultDepartmentId, effectiveMongoDeptId));

            var cats = await _context.Categories
                .Find(catFilter)
                .SortBy(c => c.Name)
                .ToListAsync(cancellationToken);

            var selectedCat = reqCat == null
                ? null
                : cats.FirstOrDefault(c =>
                    string.Equals(c.Id, reqCat, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.Name, reqCat, StringComparison.OrdinalIgnoreCase));

            string? apiDeptId = null;
            if (selectedDept != null)
            {
                apiDeptId = effectiveDataset == "synthetic"
                    ? $"syn_dept_{selectedDept.Code.ToLowerInvariant()}"
                    : selectedDept.Id;
            }
            else if (reqDept != null)
            {
                apiDeptId = reqDept;
            }

            string? apiCatId = null;
            if (selectedCat != null)
            {
                apiCatId = effectiveDataset == "synthetic" ? selectedCat.Name : selectedCat.Id;
            }
            else if (reqCat != null)
            {
                apiCatId = reqCat;
            }

            return new ReferenceContextData(
                DepartmentOptions: depts.Select(d => new SelectListItem
                {
                    Value = d.Id,
                    Text = $"{d.Name} ({d.Code})",
                    Selected = !string.IsNullOrEmpty(effectiveMongoDeptId) &&
                               string.Equals(d.Id, effectiveMongoDeptId, StringComparison.OrdinalIgnoreCase)
                }).ToList(),
                CategoryOptions: cats.Select(c => new SelectListItem
                {
                    Value = c.Id,
                    Text = c.Name,
                    Selected = selectedCat != null &&
                               string.Equals(c.Id, selectedCat.Id, StringComparison.OrdinalIgnoreCase)
                }).ToList(),
                SelectedMongoDepartmentId: effectiveMongoDeptId,
                SelectedDepartmentDisplayName: selectedDept != null ? $"{selectedDept.Name} ({selectedDept.Code})" : "All 5 Departments",
                ApiDepartmentId: apiDeptId,
                ApiCategoryId: apiCatId,
                SyntheticDepartmentIdMap: synDeptMap);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load department/category reference options for predictive dashboard.");
            return new ReferenceContextData(
                DepartmentOptions: new List<SelectListItem>(),
                CategoryOptions: new List<SelectListItem>(),
                SelectedMongoDepartmentId: reqDept,
                SelectedDepartmentDisplayName: reqDept == null ? "All 5 Departments" : "Selected Department",
                ApiDepartmentId: reqDept,
                ApiCategoryId: reqCat,
                SyntheticDepartmentIdMap: new Dictionary<string, string>());
        }
    }

    private async Task<(List<Complaint> Complaints, Dictionary<string, int> CitizenEvidenceCounts)> LoadActiveQueueAsync(
        string? departmentObjectId,
        CancellationToken cancellationToken)
    {
        try
        {
            var filter = string.IsNullOrWhiteSpace(departmentObjectId)
                ? Builders<Complaint>.Filter.In(c => c.Status, ActivePreResolutionStatuses)
                : Builders<Complaint>.Filter.And(
                    Builders<Complaint>.Filter.In(c => c.Status, ActivePreResolutionStatuses),
                    Builders<Complaint>.Filter.Eq(c => c.AssignedDepartmentId, departmentObjectId));

            var complaints = await _context.Complaints
                .Find(filter)
                .ToListAsync(cancellationToken);

            var evCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (complaints.Count > 0)
            {
                var ids = complaints.Select(c => c.Id).ToList();
                var citizenEvFilter = Builders<EvidenceAttachment>.Filter.And(
                    Builders<EvidenceAttachment>.Filter.In(e => e.ComplaintId, ids),
                    Builders<EvidenceAttachment>.Filter.Eq(e => e.IsDeleted, false),
                    Builders<EvidenceAttachment>.Filter.In(e => e.EvidenceType,
                        new[] { EvidenceType.CitizenInitial, EvidenceType.CitizenFollowUp }));

                var citizenEvidence = await _context.EvidenceAttachments
                    .Find(citizenEvFilter)
                    .ToListAsync(cancellationToken);

                foreach (var grp in citizenEvidence.GroupBy(e => e.ComplaintId))
                {
                    evCounts[grp.Key] = grp.Count();
                }
            }

            return (complaints, evCounts);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load active complaint queue for SLA delay-risk overview.");
            return (new List<Complaint>(), new Dictionary<string, int>());
        }
    }

    private static bool IsOfflineError(string? errorMessage) =>
        !string.IsNullOrWhiteSpace(errorMessage) &&
        (errorMessage.Contains("Service Unavailable", StringComparison.OrdinalIgnoreCase) ||
         errorMessage.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
         errorMessage.Contains("offline", StringComparison.OrdinalIgnoreCase) ||
         errorMessage.Contains("unreachable", StringComparison.OrdinalIgnoreCase));

    private sealed record ReferenceContextData(
        List<SelectListItem> DepartmentOptions,
        List<SelectListItem> CategoryOptions,
        string? SelectedMongoDepartmentId,
        string SelectedDepartmentDisplayName,
        string? ApiDepartmentId,
        string? ApiCategoryId,
        Dictionary<string, string> SyntheticDepartmentIdMap);
}
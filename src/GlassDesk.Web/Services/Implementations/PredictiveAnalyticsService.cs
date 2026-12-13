using System.Security.Claims;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace GlassDesk.Web.Services.Implementations;

public class PredictiveAnalyticsService : IPredictiveAnalyticsService
{
    private readonly IIdsPredictionClient _client;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PredictiveAnalyticsService> _logger;

    private static readonly HashSet<ComplaintStatus> ActivePreResolutionStatuses = new()
    {
        ComplaintStatus.VerifiedAssigned,
        ComplaintStatus.Transferred,
        ComplaintStatus.InProgress,
        ComplaintStatus.Reopened
    };

    public PredictiveAnalyticsService(
        IIdsPredictionClient client,
        ILogger<PredictiveAnalyticsService> logger,
        TimeProvider? timeProvider = null)
    {
        _client = client;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<WorkflowResult<IdsDemandPredictionResponseDto>> GetDemandForecastAsync(
        int horizonDays,
        string? requestedDataset,
        string? requestedDepartmentId,
        string? categoryId,
        ClaimsPrincipal? user,
        CancellationToken cancellationToken = default)
    {
        var scopeResult = ResolveRoleAndDepartmentScope(requestedDataset, requestedDepartmentId, user);
        if (!scopeResult.Success || scopeResult.Value == null)
        {
            return WorkflowResult<IdsDemandPredictionResponseDto>.Fail(
                scopeResult.ErrorMessage ?? "Unauthorized: Predictive demand access denied.");
        }

        var scope = scopeResult.Value;
        var clampedHorizon = Math.Clamp(horizonDays, 1, 90);

        var request = new IdsDemandPredictionRequest
        {
            Dataset = scope.EffectiveDataset,
            HorizonDays = clampedHorizon,
            DepartmentId = scope.EffectiveDepartmentId,
            CategoryId = string.IsNullOrWhiteSpace(categoryId) ? null : categoryId.Trim()
        };

        return await _client.PredictDemandAsync(request, cancellationToken);
    }

    public async Task<WorkflowResult<IdsDepartmentPerformancePredictionResponseDto>> GetDepartmentPerformanceForecastAsync(
        int horizonPeriods,
        string? requestedDataset,
        string? requestedDepartmentId,
        ClaimsPrincipal? user,
        CancellationToken cancellationToken = default)
    {
        var scopeResult = ResolveRoleAndDepartmentScope(requestedDataset, requestedDepartmentId, user);
        if (!scopeResult.Success || scopeResult.Value == null)
        {
            return WorkflowResult<IdsDepartmentPerformancePredictionResponseDto>.Fail(
                scopeResult.ErrorMessage ?? "Unauthorized: Department performance prediction access denied.");
        }

        var scope = scopeResult.Value;
        var clampedHorizon = Math.Clamp(horizonPeriods, 1, 6);

        var request = new IdsDepartmentPerformancePredictionRequest
        {
            Dataset = scope.EffectiveDataset,
            DepartmentId = scope.EffectiveDepartmentId,
            HorizonPeriods = clampedHorizon
        };

        return await _client.PredictDepartmentPerformanceAsync(request, cancellationToken);
    }

    public async Task<WorkflowResult<IdsHotspotPredictionResponseDto>> GetHotspotForecastAsync(
        int horizonWeeks,
        int topK,
        string? requestedDataset,
        string? categoryId,
        ClaimsPrincipal? user,
        CancellationToken cancellationToken = default,
        string? requestedDepartmentId = null)
    {
        var scopeResult = ResolveRoleAndDepartmentScope(requestedDataset, requestedDepartmentId, user);
        if (!scopeResult.Success || scopeResult.Value == null)
        {
            return WorkflowResult<IdsHotspotPredictionResponseDto>.Fail(
                scopeResult.ErrorMessage ?? "Unauthorized: Hotspot forecast access denied.");
        }

        var scope = scopeResult.Value;
        if (!scope.IsAdmin && !scope.IsSupervisor)
        {
            _logger.LogWarning("Predictive hotspot access denied for non-supervisor/non-admin role.");
            return WorkflowResult<IdsHotspotPredictionResponseDto>.Fail(
                "Unauthorized: Cross-department hotspot forecasts are restricted to Supervisors and Administrators.");
        }

        var request = new IdsHotspotPredictionRequest
        {
            Dataset = scope.EffectiveDataset,
            HorizonWeeks = Math.Clamp(horizonWeeks, 1, 8),
            DepartmentId = scope.EffectiveDepartmentId,
            CategoryId = string.IsNullOrWhiteSpace(categoryId) ? null : categoryId.Trim(),
            TopK = Math.Clamp(topK, 1, 10)
        };

        return await _client.PredictHotspotsAsync(request, cancellationToken);
    }

    public async Task<WorkflowResult<IdsDelayRiskPredictionResponseDto>> GetComplaintDelayRiskAsync(
        Complaint complaint,
        int citizenEvidenceCount,
        string? requestedDataset,
        ClaimsPrincipal? user,
        CancellationToken cancellationToken = default)
    {
        if (complaint == null)
        {
            return WorkflowResult<IdsDelayRiskPredictionResponseDto>.Fail("Complaint record is required.");
        }

        var scopeResult = ResolveRoleAndDepartmentScope(requestedDataset, complaint.AssignedDepartmentId, user);
        if (!scopeResult.Success || scopeResult.Value == null)
        {
            return WorkflowResult<IdsDelayRiskPredictionResponseDto>.Fail(
                scopeResult.ErrorMessage ?? "Unauthorized: Delay-risk evaluation denied.");
        }

        var scope = scopeResult.Value;
        if (scope.IsDepartmentOfficer &&
            !string.Equals(complaint.AssignedDepartmentId, scope.EffectiveDepartmentId, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Department Officer attempted delay-risk prediction for a complaint outside their department.");
            return WorkflowResult<IdsDelayRiskPredictionResponseDto>.Fail(
                "Unauthorized: Complaint is not assigned to your municipal department.");
        }

        if (!ActivePreResolutionStatuses.Contains(complaint.Status))
        {
            return WorkflowResult<IdsDelayRiskPredictionResponseDto>.Fail(
                $"Delay-risk advisory is only applicable to active assigned complaints (current status: {complaint.Status}).");
        }

        if (string.IsNullOrWhiteSpace(complaint.AssignedDepartmentId) || string.IsNullOrWhiteSpace(complaint.CategoryId))
        {
            return WorkflowResult<IdsDelayRiskPredictionResponseDto>.Fail(
                "Delay-risk evaluation requires an assigned department and category.");
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var request = BuildDelayRiskRequest(complaint, citizenEvidenceCount, scope.EffectiveDataset, nowUtc, overrideDeptId: null);
        return await _client.PredictDelayRiskAsync(request, cancellationToken);
    }

    public async Task<WorkflowResult<DelayRiskDashboardOverviewViewModel>> EvaluateActiveQueueDelayRiskAsync(
        IReadOnlyList<Complaint> activeComplaints,
        IReadOnlyDictionary<string, int> citizenEvidenceCounts,
        string? requestedDataset,
        ClaimsPrincipal? user,
        int maxEvaluate = 20,
        IReadOnlyDictionary<string, string>? syntheticDepartmentIdMap = null,
        CancellationToken cancellationToken = default)
    {
        var scopeResult = ResolveRoleAndDepartmentScope(requestedDataset, requestedDepartmentId: null, user);
        if (!scopeResult.Success || scopeResult.Value == null)
        {
            return WorkflowResult<DelayRiskDashboardOverviewViewModel>.Fail(
                scopeResult.ErrorMessage ?? "Unauthorized: Delay-risk overview denied.");
        }

        var scope = scopeResult.Value;
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;

        var eligible = activeComplaints
            .Where(c =>
                c != null &&
                ActivePreResolutionStatuses.Contains(c.Status) &&
                !string.IsNullOrWhiteSpace(c.AssignedDepartmentId) &&
                !string.IsNullOrWhiteSpace(c.CategoryId) &&
                (!scope.IsDepartmentOfficer ||
                 string.Equals(c.AssignedDepartmentId, scope.EffectiveDepartmentId, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var ordered = eligible
            .OrderBy(c => c.ResolutionSlaDeadlineUtc ?? DateTime.MaxValue)
            .ThenByDescending(c => c.OfficialPriority ?? PriorityLevel.Normal)
            .ThenBy(c => c.CreatedAtUtc)
            .ToList();

        var overview = new DelayRiskDashboardOverviewViewModel
        {
            TotalActiveInScopeCount = ordered.Count,
            Provenance = scope.EffectiveDataset
        };

        if (ordered.Count == 0)
        {
            return WorkflowResult<DelayRiskDashboardOverviewViewModel>.Ok(overview);
        }

        var detailController = scope.IsDepartmentOfficer
            ? "Department"
            : (scope.IsSupervisor ? "Supervisor" : null);

        var capped = ordered.Take(Math.Clamp(maxEvaluate, 1, 50)).ToList();
        var rows = new List<ActiveComplaintDelayRiskRowViewModel>(capped.Count);

        foreach (var complaint in capped)
        {
            var evCount = citizenEvidenceCounts.TryGetValue(complaint.Id, out var cnt) ? cnt : 0;
            string? mappedDept = null;
            if (scope.EffectiveDataset == "synthetic" &&
                syntheticDepartmentIdMap != null &&
                complaint.AssignedDepartmentId != null &&
                syntheticDepartmentIdMap.TryGetValue(complaint.AssignedDepartmentId, out var synId))
            {
                mappedDept = synId;
            }

            var req = BuildDelayRiskRequest(complaint, evCount, scope.EffectiveDataset, nowUtc, mappedDept);
            var res = await _client.PredictDelayRiskAsync(req, cancellationToken);
            if (!res.Success || res.Value == null)
            {
                return WorkflowResult<DelayRiskDashboardOverviewViewModel>.Fail(
                    res.ErrorMessage ?? "Unable to evaluate SLA delay-risk queue.");
            }

            var dto = res.Value;
            overview.ModelName = dto.ModelName;
            overview.ModelVersion = dto.ModelVersion;
            overview.DatasetVersion = dto.DatasetVersion;
            overview.ReadinessStatus = dto.ReadinessStatus;
            overview.EvaluationPrAuc = dto.EvaluationPrAuc;
            overview.GeneratedAtUtc = dto.GeneratedAtUtc;
            overview.ThresholdPolicy = dto.ThresholdPolicy;
            overview.Limitations = dto.Limitations;
            overview.Provenance = dto.Provenance;

            var deadline = complaint.ResolutionSlaDeadlineUtc.HasValue
                ? EnsureUtc(complaint.ResolutionSlaDeadlineUtc.Value)
                : (DateTime?)null;
            var isOverdue = deadline.HasValue && nowUtc > deadline.Value;

            if (isOverdue)
            {
                overview.AlreadyOverdueCount++;
            }

            switch (dto.RiskTier)
            {
                case "High":
                    overview.HighRiskCount++;
                    if (isOverdue) overview.OverdueHighCount++;
                    else
                    {
                        overview.BeforeDeadlineHighCount++;
                        overview.PredictedAtRiskBeforeDeadlineCount++;
                    }
                    break;
                case "Medium":
                    overview.MediumRiskCount++;
                    if (isOverdue) overview.OverdueMediumCount++;
                    else
                    {
                        overview.BeforeDeadlineMediumCount++;
                        overview.PredictedAtRiskBeforeDeadlineCount++;
                    }
                    break;
                default:
                    overview.LowRiskCount++;
                    if (isOverdue) overview.OverdueLowCount++;
                    else overview.BeforeDeadlineLowCount++;
                    break;
            }

            rows.Add(new ActiveComplaintDelayRiskRowViewModel
            {
                PublicComplaintId = complaint.PublicComplaintId,
                ComplaintId = complaint.Id,
                DepartmentName = string.IsNullOrWhiteSpace(complaint.AssignedDepartmentName) ? "Assigned Department" : complaint.AssignedDepartmentName,
                ApproximateArea = string.IsNullOrWhiteSpace(complaint.ApproximateArea) ? "Unknown" : complaint.ApproximateArea,
                CategoryName = complaint.CategoryName,
                StatusLabel = complaint.Status.ToString(),
                OfficialPriorityLabel = complaint.OfficialPriority?.ToString() ?? "Normal",
                ResolutionSlaDeadlineUtc = deadline,
                IsAlreadyOverdue = isOverdue,
                TimeStateLabel = FormatDeadlineTimeState(deadline, nowUtc),
                BreachProbability = dto.BreachProbability,
                RiskTier = dto.RiskTier,
                DisplayBadge = dto.DisplayBadge,
                ContributingFactors = dto.ContributingFactors,
                Provenance = dto.Provenance,
                DetailController = detailController
            });
        }

        overview.EvaluatedCount = rows.Count;
        overview.ActiveRiskRows = rows
            .OrderByDescending(r => r.RiskTier == "High" ? 3 : r.RiskTier == "Medium" ? 2 : 1)
            .ThenByDescending(r => r.BreachProbability)
            .ThenBy(r => r.ResolutionSlaDeadlineUtc ?? DateTime.MaxValue)
            .ToList();

        return WorkflowResult<DelayRiskDashboardOverviewViewModel>.Ok(overview);
    }

    private static IdsDelayRiskPredictionRequest BuildDelayRiskRequest(
        Complaint complaint,
        int citizenEvidenceCount,
        string effectiveDataset,
        DateTime nowUtc,
        string? overrideDeptId)
    {
        double? initialAckDelayHours = null;
        if (complaint.AssignedAtUtc.HasValue && complaint.AcknowledgedAtUtc.HasValue)
        {
            var diff = (complaint.AcknowledgedAtUtc.Value - complaint.AssignedAtUtc.Value).TotalHours;
            if (diff >= 0)
            {
                initialAckDelayHours = Math.Round(diff, 2);
            }
        }

        var officialPriority = complaint.OfficialPriority.HasValue
            ? Math.Clamp((int)complaint.OfficialPriority.Value, 1, 4)
            : 2;
        var citizenUrgency = Math.Clamp((int)complaint.CitizenUrgency, 1, 3);

        // Strictly transmit pre-prediction non-PII features only (no Title, Description, CitizenId, Status, or outcome dates)
        var features = new IdsComplaintInferenceFeaturesDto
        {
            AssignedDepartmentId = !string.IsNullOrWhiteSpace(overrideDeptId)
                ? overrideDeptId
                : (complaint.AssignedDepartmentId ?? string.Empty),
            CategoryId = complaint.CategoryId,
            ApproximateArea = string.IsNullOrWhiteSpace(complaint.ApproximateArea) ? "Unknown" : complaint.ApproximateArea,
            OfficialPriority = officialPriority,
            CitizenUrgency = citizenUrgency,
            TransferCount = Math.Max(0, complaint.TransferCount),
            CitizenEvidenceCount = Math.Max(0, citizenEvidenceCount),
            CreatedAtUtc = EnsureUtc(complaint.CreatedAtUtc),
            AssignedAtUtc = complaint.AssignedAtUtc.HasValue ? EnsureUtc(complaint.AssignedAtUtc.Value) : null,
            AcknowledgedAtUtc = complaint.AcknowledgedAtUtc.HasValue ? EnsureUtc(complaint.AcknowledgedAtUtc.Value) : null,
            AckDeadlineUtc = complaint.AckDeadlineUtc.HasValue ? EnsureUtc(complaint.AckDeadlineUtc.Value) : null,
            ResolutionSlaDeadlineUtc = complaint.ResolutionSlaDeadlineUtc.HasValue ? EnsureUtc(complaint.ResolutionSlaDeadlineUtc.Value) : null,
            InitialAckDelayHours = initialAckDelayHours,
            PredictionTimeUtc = nowUtc
        };

        return new IdsDelayRiskPredictionRequest
        {
            Dataset = effectiveDataset,
            ComplaintFeatures = features
        };
    }

    private static string FormatDeadlineTimeState(DateTime? deadlineUtc, DateTime nowUtc)
    {
        if (!deadlineUtc.HasValue)
        {
            return "SLA Deadline Not Set";
        }

        var delta = deadlineUtc.Value - nowUtc;
        var absHours = Math.Abs(delta.TotalHours);
        string spanText = absHours >= 48
            ? $"{(absHours / 24.0):F1}d"
            : $"{absHours:F1}h";

        return delta.TotalSeconds < 0
            ? $"Overdue by {spanText}"
            : $"{spanText} remaining";
    }

    private WorkflowResult<ResolvedPredictionScope> ResolveRoleAndDepartmentScope(
        string? requestedDataset,
        string? requestedDepartmentId,
        ClaimsPrincipal? user)
    {
        if (user == null || user.Identity?.IsAuthenticated != true)
        {
            return WorkflowResult<ResolvedPredictionScope>.Fail(
                "Unauthorized: Authentication is required to access predictive analytics.");
        }

        var isAdmin = user.IsInRole(UserRole.Administrator.ToString());
        var isSupervisor = user.IsInRole(UserRole.Supervisor.ToString());
        var isDeptOfficer = user.IsInRole(UserRole.DepartmentOfficer.ToString());

        if (!isAdmin && !isSupervisor && !isDeptOfficer)
        {
            return WorkflowResult<ResolvedPredictionScope>.Fail(
                "Unauthorized: Predictive analytics is restricted to Administrator, Supervisor, and Department Officer roles.");
        }

        // Only Administrator may inspect synthetic benchmark predictions; staff oversight uses real provenance mode
        var effectiveDataset = (isAdmin && string.Equals(requestedDataset?.Trim(), "synthetic", StringComparison.OrdinalIgnoreCase))
            ? "synthetic"
            : "real";

        string? effectiveDeptId = null;
        if (isDeptOfficer)
        {
            var claimDeptId = user.FindFirstValue("DepartmentId")?.Trim();
            if (string.IsNullOrWhiteSpace(claimDeptId))
            {
                _logger.LogWarning("Predictive access denied: DepartmentOfficer lacks DepartmentId claim.");
                return WorkflowResult<ResolvedPredictionScope>.Fail(
                    "Unauthorized: Your staff account is not assigned to any municipal department.");
            }

            if (!string.IsNullOrWhiteSpace(requestedDepartmentId) &&
                !string.Equals(requestedDepartmentId.Trim(), claimDeptId, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("DepartmentOfficer attempted cross-department predictive access.");
                return WorkflowResult<ResolvedPredictionScope>.Fail(
                    "Unauthorized: Department Officers may only access predictive insights for their assigned department.");
            }

            effectiveDeptId = claimDeptId;
        }
        else
        {
            effectiveDeptId = string.IsNullOrWhiteSpace(requestedDepartmentId) ? null : requestedDepartmentId.Trim();
        }

        return WorkflowResult<ResolvedPredictionScope>.Ok(new ResolvedPredictionScope(
            EffectiveDataset: effectiveDataset,
            EffectiveDepartmentId: effectiveDeptId,
            IsAdmin: isAdmin,
            IsSupervisor: isSupervisor,
            IsDepartmentOfficer: isDeptOfficer));
    }

    private static DateTime EnsureUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private sealed record ResolvedPredictionScope(
        string EffectiveDataset,
        string? EffectiveDepartmentId,
        bool IsAdmin,
        bool IsSupervisor,
        bool IsDepartmentOfficer);
}

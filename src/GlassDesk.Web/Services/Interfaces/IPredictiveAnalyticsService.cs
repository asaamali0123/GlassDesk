using System.Security.Claims;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Models.ViewModels;

namespace GlassDesk.Web.Services.Interfaces;

/// <summary>
/// Role-authorized, advisory-only orchestration layer for Phase 3 Module 5 predictive endpoints.
/// Enforces server-side RBAC, DepartmentId claim isolation, provenance restrictions, and zero workflow mutation.
/// </summary>
public interface IPredictiveAnalyticsService
{
    Task<WorkflowResult<IdsDemandPredictionResponseDto>> GetDemandForecastAsync(
        int horizonDays,
        string? requestedDataset,
        string? requestedDepartmentId,
        string? categoryId,
        ClaimsPrincipal? user,
        CancellationToken cancellationToken = default);

    Task<WorkflowResult<IdsDepartmentPerformancePredictionResponseDto>> GetDepartmentPerformanceForecastAsync(
        int horizonPeriods,
        string? requestedDataset,
        string? requestedDepartmentId,
        ClaimsPrincipal? user,
        CancellationToken cancellationToken = default);

    Task<WorkflowResult<IdsHotspotPredictionResponseDto>> GetHotspotForecastAsync(
        int horizonWeeks,
        int topK,
        string? requestedDataset,
        string? categoryId,
        ClaimsPrincipal? user,
        CancellationToken cancellationToken = default,
        string? requestedDepartmentId = null);

    Task<WorkflowResult<IdsDelayRiskPredictionResponseDto>> GetComplaintDelayRiskAsync(
        Complaint complaint,
        int citizenEvidenceCount,
        string? requestedDataset,
        ClaimsPrincipal? user,
        CancellationToken cancellationToken = default);

    Task<WorkflowResult<DelayRiskDashboardOverviewViewModel>> EvaluateActiveQueueDelayRiskAsync(
        IReadOnlyList<Complaint> activeComplaints,
        IReadOnlyDictionary<string, int> citizenEvidenceCounts,
        string? requestedDataset,
        ClaimsPrincipal? user,
        int maxEvaluate = 20,
        IReadOnlyDictionary<string, string>? syntheticDepartmentIdMap = null,
        CancellationToken cancellationToken = default);
}

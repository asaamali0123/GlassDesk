using GlassDesk.Web.Models.Dtos;

namespace GlassDesk.Web.Services.Interfaces;

/// <summary>
/// Typed HTTP client communicating with the Python FastAPI predictive endpoints
/// (/api/v1/predictions/*) using X-Ids-Api-Key fail-closed authentication.
/// </summary>
public interface IIdsPredictionClient
{
    Task<WorkflowResult<IdsDemandPredictionResponseDto>> PredictDemandAsync(
        IdsDemandPredictionRequest request,
        CancellationToken cancellationToken = default);

    Task<WorkflowResult<IdsDelayRiskPredictionResponseDto>> PredictDelayRiskAsync(
        IdsDelayRiskPredictionRequest request,
        CancellationToken cancellationToken = default);

    Task<WorkflowResult<IdsDepartmentPerformancePredictionResponseDto>> PredictDepartmentPerformanceAsync(
        IdsDepartmentPerformancePredictionRequest request,
        CancellationToken cancellationToken = default);

    Task<WorkflowResult<IdsHotspotPredictionResponseDto>> PredictHotspotsAsync(
        IdsHotspotPredictionRequest request,
        CancellationToken cancellationToken = default);
}

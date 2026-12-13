using GlassDesk.Web.Models.Dtos;

namespace GlassDesk.Web.Services.Interfaces;

public interface IIdsAnalyticsClient
{
    /// <summary>
    /// Authenticated HTTP call to Python FastAPI endpoint:
    /// GET /api/v1/analytics/report
    /// Injects X-Ids-Api-Key, applies timeouts, handles 401/429/503/timeout fail-closed.
    /// Never logs API keys or raw payloads.
    /// </summary>
    Task<WorkflowResult<IdsAnalyticsReportDto>> GetDescriptiveReportAsync(
        IdsAnalyticsQueryRequest request,
        CancellationToken cancellationToken = default);
}
using System.Text.Json.Serialization;
using GlassDesk.Web.Models.Dtos;

namespace GlassDesk.Web.Services.Interfaces;

public record IdsSyncResultDto
{
    [JsonPropertyName("status")]
    public string Status { get; init; } = string.Empty;

    [JsonPropertyName("total_complaints")]
    public int TotalComplaints { get; init; }

    [JsonPropertyName("synced_at_utc")]
    public DateTime SyncedAtUtc { get; init; }
}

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

    /// <summary>
    /// Triggers Python FastAPI POST /api/v1/analytics/sync so curated_real_complaints.parquet
    /// refreshes from C# GET /api/internal/v1/analytics-extract.
    /// </summary>
    Task<WorkflowResult<IdsSyncResultDto>> SyncRealDatasetAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(WorkflowResult<IdsSyncResultDto>.Fail("Sync is not supported by this client instance."));
}
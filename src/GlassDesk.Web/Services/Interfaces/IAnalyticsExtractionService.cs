using GlassDesk.Web.Models.Dtos;

namespace GlassDesk.Web.Services.Interfaces;

public interface IAnalyticsExtractionService
{
    Task<WorkflowResult<AnalyticsExtractResponseDto>> ExtractAnonymizedBatchAsync(
        AnalyticsExtractRequest request,
        CancellationToken cancellationToken = default);
}
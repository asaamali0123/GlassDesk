using System.Net;
using System.Text.Json;
using GlassDesk.Web.Data;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GlassDesk.Web.Services.Implementations;

public class IdsAnalyticsClient : IIdsAnalyticsClient
{
    private readonly HttpClient _httpClient;
    private readonly IOptions<IdsAnalyticsClientSettings> _options;
    private readonly ILogger<IdsAnalyticsClient> _logger;

    public const string InboundApiKeyHeader = "X-Ids-Api-Key";

    public IdsAnalyticsClient(
        HttpClient httpClient,
        IOptions<IdsAnalyticsClientSettings> options,
        ILogger<IdsAnalyticsClient> logger)
    {
        _httpClient = httpClient;
        _options = options;
        _logger = logger;
    }

    public async Task<WorkflowResult<IdsAnalyticsReportDto>> GetDescriptiveReportAsync(
        IdsAnalyticsQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        var settings = _options.Value;
        var apiKey = settings.ApiKey?.Trim();
        var baseUrl = settings.BaseUrl?.Trim();

        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            _logger.LogError("IdsAnalyticsClient rejected: IdsAnalyticsClientSettings:BaseUrl is not configured.");
            return WorkflowResult<IdsAnalyticsReportDto>.Fail(
                "Service Unavailable: Analytics service endpoint is not configured.");
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogError("IdsAnalyticsClient rejected: IdsAnalyticsClientSettings:ApiKey is not configured.");
            return WorkflowResult<IdsAnalyticsReportDto>.Fail(
                "Service Unavailable: Analytics service authorization key is not configured.");
        }

        var queryParams = new List<string>
        {
            $"dataset={Uri.EscapeDataString(request.Dataset)}"
        };

        if (request.FromUtc.HasValue)
        {
            queryParams.Add($"from_utc={Uri.EscapeDataString(request.FromUtc.Value.ToString("O"))}");
        }

        if (request.ToUtc.HasValue)
        {
            queryParams.Add($"to_utc={Uri.EscapeDataString(request.ToUtc.Value.ToString("O"))}");
        }

        if (request.AsOfUtc.HasValue)
        {
            queryParams.Add($"as_of_utc={Uri.EscapeDataString(request.AsOfUtc.Value.ToString("O"))}");
        }

        if (!string.IsNullOrWhiteSpace(request.DepartmentId))
        {
            queryParams.Add($"department_id={Uri.EscapeDataString(request.DepartmentId.Trim())}");
        }

        if (request.MinSampleThreshold > 0)
        {
            queryParams.Add($"min_sample_threshold={request.MinSampleThreshold}");
        }

        var endpoint = "/api/v1/analytics/report?" + string.Join("&", queryParams);
        var requestUri = new Uri(new Uri(baseUrl.TrimEnd('/') + "/"), endpoint.TrimStart('/'));

        using var httpRequest = new HttpRequestMessage(HttpMethod.Get, requestUri);
        httpRequest.Headers.Add(InboundApiKeyHeader, apiKey);
        httpRequest.Headers.Add("Accept", "application/json");

        try
        {
            using var response = await _httpClient.SendAsync(
                httpRequest,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
                var report = await JsonSerializer.DeserializeAsync<IdsAnalyticsReportDto>(
                    contentStream,
                    cancellationToken: cancellationToken);

                if (report == null)
                {
                    _logger.LogError("IdsAnalyticsClient: Python service returned null response body.");
                    return WorkflowResult<IdsAnalyticsReportDto>.Fail("Analytics service returned empty response.");
                }

                return WorkflowResult<IdsAnalyticsReportDto>.Ok(report);
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                _logger.LogWarning("IdsAnalyticsClient received HTTP 401 Unauthorized from Python IDS service.");
                return WorkflowResult<IdsAnalyticsReportDto>.Fail(
                    "Unauthorized: Analytics service rejected X-Ids-Api-Key.");
            }

            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                _logger.LogError("IdsAnalyticsClient received HTTP 503 from Python IDS service.");
                return WorkflowResult<IdsAnalyticsReportDto>.Fail(
                    "Service Unavailable: Python analytics microservice is unconfigured or unavailable.");
            }

            if (response.StatusCode == (HttpStatusCode)429)
            {
                _logger.LogWarning("IdsAnalyticsClient rate-limited by Python IDS service (HTTP 429).");
                return WorkflowResult<IdsAnalyticsReportDto>.Fail(
                    "Too Many Requests: Analytics service rate limit reached. Please try again later.");
            }

            if (response.StatusCode == HttpStatusCode.BadRequest || response.StatusCode == (HttpStatusCode)422)
            {
                var errorText = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogWarning("IdsAnalyticsClient received HTTP {Status} validation error.", (int)response.StatusCode);
                return WorkflowResult<IdsAnalyticsReportDto>.Fail($"Analytics validation error: {errorText}");
            }

            _logger.LogError("IdsAnalyticsClient received unexpected HTTP {Status} from Python IDS.", (int)response.StatusCode);
            return WorkflowResult<IdsAnalyticsReportDto>.Fail(
                $"Analytics service failed with HTTP {(int)response.StatusCode}.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("IdsAnalyticsClient request was cancelled by caller.");
            throw;
        }
        catch (TaskCanceledException ex)
        {
            _logger.LogError(ex, "IdsAnalyticsClient request timed out connecting to Python IDS service.");
            return WorkflowResult<IdsAnalyticsReportDto>.Fail(
                "Analytics service request timed out.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "IdsAnalyticsClient network error communicating with Python IDS service.");
            return WorkflowResult<IdsAnalyticsReportDto>.Fail(
                $"Analytics service network error: {ex.Message}");
        }
    }

    public async Task<WorkflowResult<IdsSyncResultDto>> SyncRealDatasetAsync(
        CancellationToken cancellationToken = default)
    {
        var settings = _options.Value;
        var apiKey = settings.ApiKey?.Trim();
        var baseUrl = settings.BaseUrl?.Trim();

        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey))
        {
            return WorkflowResult<IdsSyncResultDto>.Fail(
                "Service Unavailable: Analytics service is not configured.");
        }

        var requestUri = new Uri(new Uri(baseUrl.TrimEnd('/') + "/"), "api/v1/analytics/sync");
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, requestUri);
        httpRequest.Headers.Add(InboundApiKeyHeader, apiKey);
        httpRequest.Headers.Add("Accept", "application/json");

        try
        {
            using var response = await _httpClient.SendAsync(httpRequest, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
                var result = await JsonSerializer.DeserializeAsync<IdsSyncResultDto>(
                    contentStream,
                    cancellationToken: cancellationToken);

                if (result == null)
                {
                    return WorkflowResult<IdsSyncResultDto>.Fail("Analytics sync returned an empty response.");
                }

                return WorkflowResult<IdsSyncResultDto>.Ok(result);
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return WorkflowResult<IdsSyncResultDto>.Fail("Unauthorized: Analytics service rejected X-Ids-Api-Key.");
            }

            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                return WorkflowResult<IdsSyncResultDto>.Fail("Service Unavailable: Python analytics sync endpoint unavailable.");
            }

            return WorkflowResult<IdsSyncResultDto>.Fail(
                $"Analytics sync failed with HTTP {(int)response.StatusCode}.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "IdsAnalyticsClient sync failed connecting to Python IDS service.");
            return WorkflowResult<IdsSyncResultDto>.Fail("Service Unavailable: Could not sync live analytics data.");
        }
    }
}
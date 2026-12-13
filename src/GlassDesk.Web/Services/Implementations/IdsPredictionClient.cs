using System.Net;
using System.Text;
using System.Text.Json;
using GlassDesk.Web.Data;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GlassDesk.Web.Services.Implementations;

public class IdsPredictionClient : IIdsPredictionClient
{
    private readonly HttpClient _httpClient;
    private readonly IOptions<IdsAnalyticsClientSettings> _options;
    private readonly ILogger<IdsPredictionClient> _logger;

    public const string InboundApiKeyHeader = IdsAnalyticsClient.InboundApiKeyHeader;

    public IdsPredictionClient(
        HttpClient httpClient,
        IOptions<IdsAnalyticsClientSettings> options,
        ILogger<IdsPredictionClient> logger)
    {
        _httpClient = httpClient;
        _options = options;
        _logger = logger;
    }

    public Task<WorkflowResult<IdsDemandPredictionResponseDto>> PredictDemandAsync(
        IdsDemandPredictionRequest request,
        CancellationToken cancellationToken = default) =>
        PostPredictionAsync<IdsDemandPredictionRequest, IdsDemandPredictionResponseDto>(
            "/api/v1/predictions/demand",
            request,
            "demand forecast",
            cancellationToken);

    public Task<WorkflowResult<IdsDelayRiskPredictionResponseDto>> PredictDelayRiskAsync(
        IdsDelayRiskPredictionRequest request,
        CancellationToken cancellationToken = default) =>
        PostPredictionAsync<IdsDelayRiskPredictionRequest, IdsDelayRiskPredictionResponseDto>(
            "/api/v1/predictions/delay-risk",
            request,
            "delay-risk score",
            cancellationToken);

    public Task<WorkflowResult<IdsDepartmentPerformancePredictionResponseDto>> PredictDepartmentPerformanceAsync(
        IdsDepartmentPerformancePredictionRequest request,
        CancellationToken cancellationToken = default) =>
        PostPredictionAsync<IdsDepartmentPerformancePredictionRequest, IdsDepartmentPerformancePredictionResponseDto>(
            "/api/v1/predictions/department-performance",
            request,
            "department performance forecast",
            cancellationToken);

    public Task<WorkflowResult<IdsHotspotPredictionResponseDto>> PredictHotspotsAsync(
        IdsHotspotPredictionRequest request,
        CancellationToken cancellationToken = default) =>
        PostPredictionAsync<IdsHotspotPredictionRequest, IdsHotspotPredictionResponseDto>(
            "/api/v1/predictions/hotspots",
            request,
            "hotspot forecast",
            cancellationToken);

    private async Task<WorkflowResult<TResponse>> PostPredictionAsync<TRequest, TResponse>(
        string endpointPath,
        TRequest payload,
        string capabilityLabel,
        CancellationToken cancellationToken)
    {
        var settings = _options.Value;
        var baseUrl = settings.BaseUrl?.Trim();
        var apiKey = settings.ApiKey?.Trim();

        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            _logger.LogError("IdsPredictionClient rejected ({Capability}): IdsAnalyticsClientSettings:BaseUrl is not configured.", capabilityLabel);
            return WorkflowResult<TResponse>.Fail(
                "Service Unavailable: Predictive service endpoint is not configured.");
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogError("IdsPredictionClient rejected ({Capability}): IdsAnalyticsClientSettings:ApiKey is not configured.", capabilityLabel);
            return WorkflowResult<TResponse>.Fail(
                "Service Unavailable: Predictive service authorization key is not configured.");
        }

        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri))
        {
            _logger.LogError("IdsPredictionClient rejected ({Capability}): Invalid BaseUrl configuration.", capabilityLabel);
            return WorkflowResult<TResponse>.Fail(
                "Service Unavailable: Predictive service BaseUrl is invalid.");
        }

        var requestUri = new Uri(baseUri, endpointPath.TrimStart('/'));
        var timeoutSeconds = Math.Clamp(settings.TimeoutSeconds > 0 ? settings.TimeoutSeconds : 15, 1, 300);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, requestUri)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        httpRequest.Headers.Add(InboundApiKeyHeader, apiKey);
        httpRequest.Headers.Add("Accept", "application/json");

        try
        {
            using var response = await _httpClient.SendAsync(
                httpRequest,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token);

            if (response.IsSuccessStatusCode)
            {
                var contentStream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
                var resultDto = await JsonSerializer.DeserializeAsync<TResponse>(
                    contentStream,
                    cancellationToken: timeoutCts.Token);

                if (resultDto == null)
                {
                    _logger.LogError("IdsPredictionClient ({Capability}): Python service returned null JSON.", capabilityLabel);
                    return WorkflowResult<TResponse>.Fail("Predictive service returned an empty response.");
                }

                return WorkflowResult<TResponse>.Ok(resultDto);
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                _logger.LogWarning("IdsPredictionClient ({Capability}) received HTTP 401 Unauthorized.", capabilityLabel);
                return WorkflowResult<TResponse>.Fail(
                    "Unauthorized: Predictive service rejected X-Ids-Api-Key.");
            }

            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                _logger.LogError("IdsPredictionClient ({Capability}) received HTTP 503 Service Unavailable.", capabilityLabel);
                return WorkflowResult<TResponse>.Fail(
                    "Service Unavailable: Python IDS predictive service is unconfigured or offline.");
            }

            if (response.StatusCode == (HttpStatusCode)429)
            {
                _logger.LogWarning("IdsPredictionClient ({Capability}) rate-limited (HTTP 429).", capabilityLabel);
                return WorkflowResult<TResponse>.Fail(
                    "Too Many Requests: Predictive service rate limit reached. Please try again shortly.");
            }

            if (response.StatusCode == HttpStatusCode.BadRequest || response.StatusCode == (HttpStatusCode)422)
            {
                _logger.LogWarning("IdsPredictionClient ({Capability}) received HTTP {Status} validation error.", capabilityLabel, (int)response.StatusCode);
                return WorkflowResult<TResponse>.Fail(
                    $"Predictive request validation failed (HTTP {(int)response.StatusCode}).");
            }

            _logger.LogError("IdsPredictionClient ({Capability}) received unexpected HTTP {Status}.", capabilityLabel, (int)response.StatusCode);
            return WorkflowResult<TResponse>.Fail(
                $"Predictive service returned HTTP {(int)response.StatusCode} for {capabilityLabel}.");
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "IdsPredictionClient ({Capability}) received malformed JSON.", capabilityLabel);
            return WorkflowResult<TResponse>.Fail(
                "Predictive service returned a malformed or invalid response payload.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("IdsPredictionClient ({Capability}) request cancelled by caller.", capabilityLabel);
            throw;
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogError(ex, "IdsPredictionClient ({Capability}) request timed out after {Timeout}s.", capabilityLabel, timeoutSeconds);
            return WorkflowResult<TResponse>.Fail(
                "Service Unavailable: Predictive service request timed out.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "IdsPredictionClient ({Capability}) network error communicating with Python IDS service.", capabilityLabel);
            return WorkflowResult<TResponse>.Fail(
                "Service Unavailable: Python IDS predictive service is offline or unreachable.");
        }
    }
}

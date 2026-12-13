using System.Security.Cryptography;
using System.Text;
using GlassDesk.Web.Data;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace GlassDesk.Web.Controllers;

[ApiController]
[Route("api/internal/v1/analytics-extract")]
[AllowAnonymous]
public class InternalAnalyticsController : ControllerBase
{
    private readonly IAnalyticsExtractionService _extractionService;
    private readonly IOptions<IdsExtractionSettings> _options;
    private readonly ILogger<InternalAnalyticsController> _logger;
    private readonly IMemoryCache? _memoryCache;

    public const string HeaderKeyName = "X-Ids-Service-Key";
    public const int MaxFailedAuthAttemptsPerWindow = 10;
    public static readonly TimeSpan AuthFailureWindow = TimeSpan.FromMinutes(5);

    public InternalAnalyticsController(
        IAnalyticsExtractionService extractionService,
        IOptions<IdsExtractionSettings> options,
        ILogger<InternalAnalyticsController> logger,
        IMemoryCache? memoryCache = null)
    {
        _extractionService = extractionService;
        _options = options;
        _logger = logger;
        _memoryCache = memoryCache;
    }

    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Extract(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100,
        [FromQuery] DateTime? updatedSinceUtc = null,
        [FromQuery] DateTime? snapshotUpperBoundUtc = null,
        [FromQuery] DateTime? afterUpdatedAtUtc = null,
        [FromQuery] DateTime? afterCreatedAtUtc = null,
        [FromQuery] string? afterPublicComplaintId = null,
        CancellationToken cancellationToken = default)
    {
        // 1. Fail closed: check server-side configuration presence
        var configuredKey = _options.Value.ServiceApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(configuredKey))
        {
            _logger.LogError("Analytics extraction rejected: IdsExtractionSettings.ServiceApiKey is not configured on server.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "Service Unavailable: Analytics extraction service key is not configured."
            });
        }

        var remoteIp = HttpContext?.Connection?.RemoteIpAddress?.ToString() ?? "unknown";
        var rateLimitCacheKey = $"ids_extract_auth_fail:{remoteIp}";

        // 2. Enforce failed-authentication rate limit per client IP
        if (_memoryCache != null &&
            _memoryCache.TryGetValue(rateLimitCacheKey, out int failureCount) &&
            failureCount >= MaxFailedAuthAttemptsPerWindow)
        {
            _logger.LogWarning(
                "Analytics extraction rate-limited due to repeated authentication failures from client IP {RemoteIp}.",
                remoteIp);
            Response.Headers["Retry-After"] = ((int)AuthFailureWindow.TotalSeconds).ToString();
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                error = "Too Many Requests: Repeated authentication failures. Try again later."
            });
        }

        // 3. Validate inbound header presence, non-duplication, and non-whitespace
        if (!Request.Headers.TryGetValue(HeaderKeyName, out var headerValues) || headerValues.Count == 0)
        {
            RecordFailedAttempt(rateLimitCacheKey, remoteIp, "Missing header");
            return Unauthorized(new
            {
                error = "Unauthorized: Missing X-Ids-Service-Key header."
            });
        }

        if (headerValues.Count > 1)
        {
            RecordFailedAttempt(rateLimitCacheKey, remoteIp, "Duplicate header");
            return Unauthorized(new
            {
                error = "Unauthorized: Duplicate X-Ids-Service-Key headers are not allowed."
            });
        }

        var providedKey = headerValues[0]?.Trim();
        if (string.IsNullOrWhiteSpace(providedKey))
        {
            RecordFailedAttempt(rateLimitCacheKey, remoteIp, "Empty or whitespace header");
            return Unauthorized(new
            {
                error = "Unauthorized: Missing X-Ids-Service-Key header."
            });
        }

        // 4. Fixed-size SHA-256 constant-time comparison (eliminates length side-channel)
        var configuredHash = SHA256.HashData(Encoding.UTF8.GetBytes(configuredKey));
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(providedKey));

        if (!CryptographicOperations.FixedTimeEquals(configuredHash, providedHash))
        {
            RecordFailedAttempt(rateLimitCacheKey, remoteIp, "Invalid key");
            return Unauthorized(new
            {
                error = "Unauthorized: Invalid X-Ids-Service-Key."
            });
        }

        // Clear failure counter on valid authentication
        _memoryCache?.Remove(rateLimitCacheKey);

        // 5. Validate pagination bounds
        if (page < 1)
        {
            return BadRequest(new { error = "Validation error: Page must be greater than or equal to 1." });
        }

        if (pageSize < 1 || pageSize > 500)
        {
            return BadRequest(new
            {
                error = $"Validation error: PageSize must be between 1 and {500}."
            });
        }

        // 6. Execute extraction via service
        var request = new AnalyticsExtractRequest(
            page,
            pageSize,
            updatedSinceUtc,
            snapshotUpperBoundUtc,
            afterUpdatedAtUtc,
            afterCreatedAtUtc,
            afterPublicComplaintId);

        var result = await _extractionService.ExtractAnonymizedBatchAsync(request, cancellationToken);

        if (!result.Success || result.Value == null)
        {
            return BadRequest(new { error = result.ErrorMessage ?? "Extraction failed." });
        }

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return Ok(result.Value);
    }

    private void RecordFailedAttempt(string cacheKey, string remoteIp, string reason)
    {
        _logger.LogWarning(
            "Analytics extraction authentication failed from client IP {RemoteIp}. Reason: {Reason}.",
            remoteIp,
            reason);

        if (_memoryCache == null)
        {
            return;
        }

        var currentCount = _memoryCache.TryGetValue(cacheKey, out int existing) ? existing : 0;
        _memoryCache.Set(
            cacheKey,
            currentCount + 1,
            new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = AuthFailureWindow
            });
    }
}
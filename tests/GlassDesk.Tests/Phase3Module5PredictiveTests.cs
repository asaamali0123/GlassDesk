using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using GlassDesk.Web.Controllers;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Dsa;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace GlassDesk.Tests;

public class Phase3Module5PredictiveTests
{
    private const string TestApiKey = "test_python_pred_api_key_32chars_01";

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        private readonly Dictionary<string, object?> _data = new();
        public IDictionary<string, object?> LoadTempData(HttpContext context) => _data;

        public void SaveTempData(HttpContext context, IDictionary<string, object?> values)
        {
            _data.Clear();
            foreach (var kv in values)
            {
                _data[kv.Key] = kv.Value;
            }
        }
    }

    private sealed class MockHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handlerFunc;

        public string? LastRequestBody { get; private set; }
        public HttpRequestMessage? LastRequest { get; private set; }

        public MockHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> syncFunc)
            : this((req, _) => Task.FromResult(syncFunc(req)))
        {
        }

        public MockHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> asyncFunc)
        {
            _handlerFunc = asyncFunc;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            if (request.Content != null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            return await _handlerFunc(request, cancellationToken);
        }
    }

    private sealed class FakePredictionClient : IIdsPredictionClient
    {
        public IdsDemandPredictionRequest? LastDemandRequest { get; private set; }
        public IdsDelayRiskPredictionRequest? LastDelayRiskRequest { get; private set; }
        public IdsDepartmentPerformancePredictionRequest? LastPerformanceRequest { get; private set; }
        public IdsHotspotPredictionRequest? LastHotspotRequest { get; private set; }

        public WorkflowResult<IdsDemandPredictionResponseDto>? DemandResult { get; set; }
        public WorkflowResult<IdsDelayRiskPredictionResponseDto>? DelayRiskResult { get; set; }
        public WorkflowResult<IdsDepartmentPerformancePredictionResponseDto>? PerformanceResult { get; set; }
        public WorkflowResult<IdsHotspotPredictionResponseDto>? HotspotResult { get; set; }

        public Task<WorkflowResult<IdsDemandPredictionResponseDto>> PredictDemandAsync(
            IdsDemandPredictionRequest request,
            CancellationToken cancellationToken = default)
        {
            LastDemandRequest = request;
            return Task.FromResult(DemandResult ?? WorkflowResult<IdsDemandPredictionResponseDto>.Ok(new IdsDemandPredictionResponseDto
            {
                IsAdvisory = true,
                Provenance = request.Dataset,
                ModelName = "demand_gradient_boost_regressor",
                ModelVersion = "1.0.0",
                DatasetVersion = "1.0.0",
                GeneratedAtUtc = DateTime.UtcNow,
                HorizonDays = request.HorizonDays,
                DepartmentId = request.DepartmentId,
                CategoryId = request.CategoryId,
                TotalForecastedVolume = 120.5,
                ReadinessStatus = "Ready",
                EvaluationWape = 0.14,
                DailyForecasts = new List<IdsDailyDemandPointDto>
                {
                    new() { DateUtc = "2026-12-12", PredictedComplaintCount = 4.2, BaselineComplaintCount = 3.9, ConfidenceIntervalP10 = 2.8, ConfidenceIntervalP90 = 5.6, UncertaintyAvailable = true }
                },
                Limitations = "Advisory estimate only."
            }));
        }

        public Task<WorkflowResult<IdsDelayRiskPredictionResponseDto>> PredictDelayRiskAsync(
            IdsDelayRiskPredictionRequest request,
            CancellationToken cancellationToken = default)
        {
            LastDelayRiskRequest = request;
            return Task.FromResult(DelayRiskResult ?? WorkflowResult<IdsDelayRiskPredictionResponseDto>.Ok(new IdsDelayRiskPredictionResponseDto
            {
                IsAdvisory = true,
                Provenance = request.Dataset,
                ModelName = "sla_delay_risk_calibrated_gb",
                ModelVersion = "1.0.0",
                DatasetVersion = "1.0.0",
                GeneratedAtUtc = DateTime.UtcNow,
                BreachProbability = 0.74,
                RiskTier = "High",
                DisplayBadge = "High Risk (74%)",
                BaselineRiskProbability = 0.28,
                ContributingFactors = new List<string> { "Urgent official priority", "Prior department transfer" },
                ReadinessStatus = "Ready",
                EvaluationPrAuc = 0.81,
                ThresholdPolicy = "High >= 0.70; Medium >= 0.35; Advisory only",
                Limitations = "Never triggers automatic priority or assignment changes."
            }));
        }

        public Task<WorkflowResult<IdsDepartmentPerformancePredictionResponseDto>> PredictDepartmentPerformanceAsync(
            IdsDepartmentPerformancePredictionRequest request,
            CancellationToken cancellationToken = default)
        {
            LastPerformanceRequest = request;
            return Task.FromResult(PerformanceResult ?? WorkflowResult<IdsDepartmentPerformancePredictionResponseDto>.Ok(new IdsDepartmentPerformancePredictionResponseDto
            {
                IsAdvisory = true,
                Provenance = request.Dataset,
                ModelName = "dept_performance_statistical_baseline",
                ModelVersion = "1.0.0",
                DatasetVersion = "1.0.0",
                GeneratedAtUtc = DateTime.UtcNow,
                DepartmentId = request.DepartmentId,
                IsMlTrained = false,
                ModelType = "RollingWeightedMeanTrend",
                ReadinessStatus = "Statistical Baseline Only",
                EvaluationMase = 0.88,
                MetricForecasts = new List<IdsPerformanceMetricForecastDto>
                {
                    new() { MetricKey = "resolution_rate", MetricLabel = "Complaint Resolution Rate", HistoricalLastValue = 72.0, ForecastedValue = 74.5, Unit = "%", TrendDirection = "improving" }
                },
                Limitations = "Statistical trend baseline only."
            }));
        }

        public Task<WorkflowResult<IdsHotspotPredictionResponseDto>> PredictHotspotsAsync(
            IdsHotspotPredictionRequest request,
            CancellationToken cancellationToken = default)
        {
            LastHotspotRequest = request;
            return Task.FromResult(HotspotResult ?? WorkflowResult<IdsHotspotPredictionResponseDto>.Ok(new IdsHotspotPredictionResponseDto
            {
                IsAdvisory = true,
                Provenance = request.Dataset,
                ModelName = "locality_hotspot_poisson_baseline",
                ModelVersion = "1.0.0",
                DatasetVersion = "1.0.0",
                GeneratedAtUtc = DateTime.UtcNow,
                HorizonWeeks = request.HorizonWeeks,
                TopHotspots = new List<IdsLocalityHotspotForecastDto>
                {
                    new() { Rank = 1, ApproximateArea = "Gulberg III", CategoryId = request.CategoryId, ForecastedComplaintCount = 14.0, BaselineCount = 11.2, DensityTier = "High", IsSuppressed = false }
                },
                SuppressedLocalitiesCount = 3,
                EvaluationTopKPrecision = 0.75,
                ReadinessStatus = "Ready",
                Limitations = "K-anonymity enforced (k >= 5)."
            }));
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;
        public FixedTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
    }

    private static ClaimsPrincipal CreatePrincipal(string id, UserRole role, string? deptId = null, string? deptName = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, id),
            new(ClaimTypes.Name, id),
            new(ClaimTypes.Role, role.ToString())
        };
        if (!string.IsNullOrEmpty(deptId)) claims.Add(new Claim("DepartmentId", deptId));
        if (!string.IsNullOrEmpty(deptName)) claims.Add(new Claim("DepartmentName", deptName));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }

    private static IdsPredictionClient CreateHttpPredictionClient(
        MockHttpMessageHandler handler,
        string? baseUrl = "http://localhost:8001",
        string? apiKey = TestApiKey,
        int timeoutSeconds = 15)
    {
        var options = Options.Create(new IdsAnalyticsClientSettings
        {
            BaseUrl = baseUrl ?? string.Empty,
            ApiKey = apiKey ?? string.Empty,
            TimeoutSeconds = timeoutSeconds
        });
        return new IdsPredictionClient(new HttpClient(handler), options, NullLogger<IdsPredictionClient>.Instance);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GlassDesk.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static Complaint CreateSampleComplaint(
        ComplaintStatus status = ComplaintStatus.InProgress,
        string deptId = "dept_ws",
        PriorityLevel? officialPriority = PriorityLevel.High)
    {
        var created = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        return new Complaint
        {
            Id = ObjectId.GenerateNewId().ToString(),
            PublicComplaintId = "GD-20261201-PRED",
            CitizenId = "cit_private_123",
            CitizenFullName = "Private Citizen Name",
            CitizenEmail = "citizen.private@example.com",
            Title = "Sensitive Pipe Burst Outside Private Residence",
            Description = "Detailed private complaint description near house #12.",
            ApproximateArea = "Model Town",
            CategoryId = "cat_water_leak",
            CategoryName = "Water Pipeline Leak",
            AssignedDepartmentId = deptId,
            AssignedDepartmentName = "Water and Sanitation",
            Status = status,
            CitizenUrgency = UrgencyLevel.High,
            OfficialPriority = officialPriority,
            PriorityReason = "Staff internal priority note",
            TransferCount = 1,
            CreatedAtUtc = created,
            AssignedAtUtc = created.AddHours(2),
            AcknowledgedAtUtc = created.AddHours(4),
            AckDeadlineUtc = created.AddHours(14),
            ResolutionSlaDeadlineUtc = created.AddHours(50),
            ResolutionSummary = null,
            ReopenCount = 0
        };
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task IdsPredictionClient_UnconfiguredSettings_ShouldFailClosed()
    {
        var noKeyClient = CreateHttpPredictionClient(
            new MockHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)),
            apiKey: string.Empty);

        var demandRes = await noKeyClient.PredictDemandAsync(new IdsDemandPredictionRequest());
        Assert.False(demandRes.Success);
        Assert.Contains("Service Unavailable", demandRes.ErrorMessage);
        Assert.Contains("not configured", demandRes.ErrorMessage);

        var noUrlClient = CreateHttpPredictionClient(
            new MockHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)),
            baseUrl: "not-a-valid-url");

        var delayRes = await noUrlClient.PredictDelayRiskAsync(new IdsDelayRiskPredictionRequest());
        Assert.False(delayRes.Success);
        Assert.Contains("Service Unavailable", delayRes.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task IdsPredictionClient_AllFourEndpoints_ShouldPostWithApiKeyAndDeserialize()
    {
        var capturedPaths = new List<string>();
        var handler = new MockHttpMessageHandler((req, _) =>
        {
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal(TestApiKey, req.Headers.GetValues(IdsPredictionClient.InboundApiKeyHeader).Single());
            var path = req.RequestUri!.AbsolutePath;
            capturedPaths.Add(path);

            object dto = path switch
            {
                "/api/v1/predictions/demand" => new IdsDemandPredictionResponseDto
                {
                    IsAdvisory = true,
                    Provenance = "real",
                    ModelName = "demand_rf",
                    ModelVersion = "1.0.0",
                    DatasetVersion = "1.0.0",
                    GeneratedAtUtc = DateTime.UtcNow,
                    HorizonDays = 14,
                    TotalForecastedVolume = 55.2,
                    ReadinessStatus = "Ready",
                    Limitations = "Advisory forecast"
                },
                "/api/v1/predictions/delay-risk" => new IdsDelayRiskPredictionResponseDto
                {
                    IsAdvisory = true,
                    Provenance = "real",
                    ModelName = "delay_gb",
                    ModelVersion = "1.0.0",
                    DatasetVersion = "1.0.0",
                    GeneratedAtUtc = DateTime.UtcNow,
                    BreachProbability = 0.62,
                    RiskTier = "Medium",
                    DisplayBadge = "Medium Risk (62%)",
                    BaselineRiskProbability = 0.25,
                    ReadinessStatus = "Ready",
                    ThresholdPolicy = "Medium >= 0.35",
                    Limitations = "Advisory score"
                },
                "/api/v1/predictions/department-performance" => new IdsDepartmentPerformancePredictionResponseDto
                {
                    IsAdvisory = true,
                    Provenance = "real",
                    ModelName = "perf_baseline",
                    ModelVersion = "1.0.0",
                    DatasetVersion = "1.0.0",
                    GeneratedAtUtc = DateTime.UtcNow,
                    DepartmentId = "dept_ws",
                    IsMlTrained = false,
                    ModelType = "RollingTrend",
                    ReadinessStatus = "Statistical Baseline",
                    Limitations = "No fabricated ML accuracy"
                },
                "/api/v1/predictions/hotspots" => new IdsHotspotPredictionResponseDto
                {
                    IsAdvisory = true,
                    Provenance = "real",
                    ModelName = "hotspot_poisson",
                    ModelVersion = "1.0.0",
                    DatasetVersion = "1.0.0",
                    GeneratedAtUtc = DateTime.UtcNow,
                    HorizonWeeks = 4,
                    SuppressedLocalitiesCount = 2,
                    ReadinessStatus = "Ready",
                    Limitations = "k >= 5 suppression"
                },
                _ => throw new InvalidOperationException($"Unexpected path {path}")
            };

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(dto), Encoding.UTF8, "application/json")
            });
        });

        var client = CreateHttpPredictionClient(handler);

        var r1 = await client.PredictDemandAsync(new IdsDemandPredictionRequest { Dataset = "real", HorizonDays = 14 });
        var r2 = await client.PredictDelayRiskAsync(new IdsDelayRiskPredictionRequest
        {
            Dataset = "real",
            ComplaintFeatures = new IdsComplaintInferenceFeaturesDto
            {
                AssignedDepartmentId = "dept_ws",
                CategoryId = "cat_water",
                ApproximateArea = "Johar Town",
                CreatedAtUtc = DateTime.UtcNow.AddDays(-1)
            }
        });
        var r3 = await client.PredictDepartmentPerformanceAsync(new IdsDepartmentPerformancePredictionRequest { Dataset = "real", HorizonPeriods = 3 });
        var r4 = await client.PredictHotspotsAsync(new IdsHotspotPredictionRequest { Dataset = "real", HorizonWeeks = 4, TopK = 3 });

        Assert.True(r1.Success);
        Assert.Equal(55.2, r1.Value!.TotalForecastedVolume);
        Assert.True(r2.Success);
        Assert.Equal("Medium", r2.Value!.RiskTier);
        Assert.True(r3.Success);
        Assert.False(r3.Value!.IsMlTrained);
        Assert.True(r4.Success);
        Assert.Equal(2, r4.Value!.SuppressedLocalitiesCount);

        Assert.Equal(new[]
        {
            "/api/v1/predictions/demand",
            "/api/v1/predictions/delay-risk",
            "/api/v1/predictions/department-performance",
            "/api/v1/predictions/hotspots"
        }, capturedPaths);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(HttpStatusCode.Unauthorized, "Unauthorized")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "Service Unavailable")]
    [InlineData((HttpStatusCode)429, "Too Many Requests")]
    [InlineData((HttpStatusCode)422, "validation failed")]
    [InlineData(HttpStatusCode.InternalServerError, "HTTP 500")]
    public async Task IdsPredictionClient_HttpErrorStatuses_ShouldDegradeSafely(HttpStatusCode statusCode, string expectedFragment)
    {
        var client = CreateHttpPredictionClient(new MockHttpMessageHandler(_ => new HttpResponseMessage(statusCode)));
        var res = await client.PredictDemandAsync(new IdsDemandPredictionRequest());

        Assert.False(res.Success);
        Assert.Contains(expectedFragment, res.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task IdsPredictionClient_MalformedJson_Timeout_And_NetworkFailure_ShouldFailSafely()
    {
        var malformedClient = CreateHttpPredictionClient(new MockHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{not-valid-json", Encoding.UTF8, "application/json")
        }));
        var malformedRes = await malformedClient.PredictHotspotsAsync(new IdsHotspotPredictionRequest());
        Assert.False(malformedRes.Success);
        Assert.Contains("malformed", malformedRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var timeoutClient = CreateHttpPredictionClient(
            new MockHttpMessageHandler(async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }),
            timeoutSeconds: 1);
        var timeoutRes = await timeoutClient.PredictDemandAsync(new IdsDemandPredictionRequest());
        Assert.False(timeoutRes.Success);
        Assert.Contains("timed out", timeoutRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var offlineClient = CreateHttpPredictionClient(
            new MockHttpMessageHandler((_, _) => throw new HttpRequestException("Connection refused")));
        var offlineRes = await offlineClient.PredictDepartmentPerformanceAsync(new IdsDepartmentPerformancePredictionRequest());
        Assert.False(offlineRes.Success);
        Assert.Contains("Service Unavailable", offlineRes.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task PredictiveService_RoleAndDepartmentIsolation_ShouldBeEnforcedServerSide()
    {
        var fakeClient = new FakePredictionClient();
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));
        var service = new PredictiveAnalyticsService(fakeClient, NullLogger<PredictiveAnalyticsService>.Instance, clock);

        // Unauthorized roles rejected
        var citizenRes = await service.GetDemandForecastAsync(14, "real", null, null, CreatePrincipal("c1", UserRole.Citizen));
        Assert.False(citizenRes.Success);
        Assert.Contains("Unauthorized", citizenRes.ErrorMessage);

        var verifierRes = await service.GetDemandForecastAsync(14, "real", null, null, CreatePrincipal("v1", UserRole.VerificationOfficer));
        Assert.False(verifierRes.Success);

        var anonRes = await service.GetDemandForecastAsync(14, "real", null, null, null);
        Assert.False(anonRes.Success);

        // DepartmentOfficer: cannot cross-dept, cannot view synthetic, cannot view cross-dept hotspots
        var officer = CreatePrincipal("o1", UserRole.DepartmentOfficer, "dept_ws", "Water and Sanitation");
        var crossDeptRes = await service.GetDemandForecastAsync(14, "real", "dept_tr", null, officer);
        Assert.False(crossDeptRes.Success);
        Assert.Contains("Unauthorized", crossDeptRes.ErrorMessage);

        var officerSyntheticDemand = await service.GetDemandForecastAsync(14, "synthetic", "dept_ws", null, officer);
        Assert.True(officerSyntheticDemand.Success);
        Assert.Equal("real", fakeClient.LastDemandRequest!.Dataset);
        Assert.Equal("dept_ws", fakeClient.LastDemandRequest.DepartmentId);

        var officerHotspot = await service.GetHotspotForecastAsync(4, 3, "real", null, officer);
        Assert.False(officerHotspot.Success);
        Assert.Contains("Unauthorized", officerHotspot.ErrorMessage);

        // Supervisor: cross-dept real allowed, synthetic coerced to real
        var supervisor = CreatePrincipal("s1", UserRole.Supervisor);
        var supDemand = await service.GetDemandForecastAsync(30, "synthetic", "dept_tr", null, supervisor);
        Assert.True(supDemand.Success);
        Assert.Equal("real", fakeClient.LastDemandRequest!.Dataset);
        Assert.Equal("dept_tr", fakeClient.LastDemandRequest.DepartmentId);

        var supHotspot = await service.GetHotspotForecastAsync(4, 3, "synthetic", null, supervisor);
        Assert.True(supHotspot.Success);
        Assert.Equal("real", fakeClient.LastHotspotRequest!.Dataset);

        // Administrator: allowed both real and synthetic
        var admin = CreatePrincipal("a1", UserRole.Administrator);
        var admDemand = await service.GetDemandForecastAsync(30, "synthetic", null, null, admin);
        Assert.True(admDemand.Success);
        Assert.Equal("synthetic", fakeClient.LastDemandRequest!.Dataset);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task PredictiveService_DelayRisk_EnforcesActiveStatus_PrivacyFeatures_AndZeroMutation()
    {
        string? serializedOutboundPayload = null;
        var handler = new MockHttpMessageHandler(async (req, _) =>
        {
            serializedOutboundPayload = await req.Content!.ReadAsStringAsync();
            var okDto = new IdsDelayRiskPredictionResponseDto
            {
                IsAdvisory = true,
                Provenance = "real",
                ModelName = "delay_gb",
                ModelVersion = "1.2.3",
                DatasetVersion = "1.0.0",
                GeneratedAtUtc = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc),
                BreachProbability = 0.78,
                RiskTier = "High",
                DisplayBadge = "High Risk (78%)",
                BaselineRiskProbability = 0.29,
                ContributingFactors = new List<string> { "Prior transfer", "Urgent priority" },
                ReadinessStatus = "Ready",
                EvaluationPrAuc = 0.82,
                ThresholdPolicy = "High >= 0.70; Advisory only",
                Limitations = "Predictions never override official SLA priority."
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(okDto), Encoding.UTF8, "application/json")
            };
        });

        var client = CreateHttpPredictionClient(handler);
        var fixedNow = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        var service = new PredictiveAnalyticsService(client, NullLogger<PredictiveAnalyticsService>.Instance, new FixedTimeProvider(fixedNow));

        // 1. Cross-department officer must be denied
        var complaint = CreateSampleComplaint(ComplaintStatus.InProgress, "dept_ws", PriorityLevel.High);
        var wrongOfficer = CreatePrincipal("o_tr", UserRole.DepartmentOfficer, "dept_tr", "Transport");
        var crossDeptRes = await service.GetComplaintDelayRiskAsync(complaint, 2, "real", wrongOfficer);
        Assert.False(crossDeptRes.Success);
        Assert.Contains("Unauthorized", crossDeptRes.ErrorMessage);

        // 2. Non-active status must be rejected
        var closedComplaint = CreateSampleComplaint(ComplaintStatus.ClosedNoCitizenResponse, "dept_ws", PriorityLevel.High);
        var okOfficer = CreatePrincipal("o_ws", UserRole.DepartmentOfficer, "dept_ws", "Water and Sanitation");
        var closedRes = await service.GetComplaintDelayRiskAsync(closedComplaint, 1, "real", okOfficer);
        Assert.False(closedRes.Success);
        Assert.Contains("active assigned complaints", closedRes.ErrorMessage);

        // 3. Valid active complaint: check outbound JSON has zero PII / leakage fields and complaint is untouched
        var originalPriority = complaint.OfficialPriority;
        var originalStatus = complaint.Status;
        var originalDept = complaint.AssignedDepartmentId;
        var originalTransfers = complaint.TransferCount;
        var originalDeadline = complaint.ResolutionSlaDeadlineUtc;

        var validRes = await service.GetComplaintDelayRiskAsync(complaint, 2, "synthetic", okOfficer);
        Assert.True(validRes.Success);
        Assert.NotNull(validRes.Value);
        Assert.True(validRes.Value!.IsAdvisory);
        Assert.Equal("real", validRes.Value.Provenance); // DepartmentOfficer coerced to real
        Assert.Equal("1.2.3", validRes.Value.ModelVersion);
        Assert.Equal("1.0.0", validRes.Value.DatasetVersion);

        // Strict privacy / leakage check on serialized HTTP JSON
        Assert.NotNull(serializedOutboundPayload);
        Assert.DoesNotContain("Private Citizen Name", serializedOutboundPayload);
        Assert.DoesNotContain("citizen.private@example.com", serializedOutboundPayload);
        Assert.DoesNotContain("cit_private_123", serializedOutboundPayload);
        Assert.DoesNotContain("Sensitive Pipe Burst", serializedOutboundPayload);
        Assert.DoesNotContain("house #12", serializedOutboundPayload);
        Assert.DoesNotContain("\"status\"", serializedOutboundPayload);
        Assert.DoesNotContain("\"title\"", serializedOutboundPayload);
        Assert.DoesNotContain("\"description\"", serializedOutboundPayload);
        Assert.DoesNotContain("\"internal_notes\"", serializedOutboundPayload);
        Assert.DoesNotContain("\"closed_at_utc\"", serializedOutboundPayload);

        // Zero lifecycle mutation guarantee
        Assert.Equal(originalPriority, complaint.OfficialPriority);
        Assert.Equal(originalStatus, complaint.Status);
        Assert.Equal(originalDept, complaint.AssignedDepartmentId);
        Assert.Equal(originalTransfers, complaint.TransferCount);
        Assert.Equal(originalDeadline, complaint.ResolutionSlaDeadlineUtc);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PredictionsController_AuthorizeAttribute_ShouldRestrictToApprovedStaffRoles()
    {
        var attr = typeof(PredictionsController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(attr);
        Assert.Equal("Administrator,Supervisor,DepartmentOfficer", attr!.Roles);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task PredictionsController_EnforcesDepartmentOfficerRedirectAndCrossDepartmentForbid()
    {
        var fakeClient = new FakePredictionClient();
        var service = new PredictiveAnalyticsService(fakeClient, NullLogger<PredictiveAnalyticsService>.Instance);
        var context = new GlassDeskDbContext(Options.Create(new MongoDbSettings
        {
            ConnectionString = "mongodb://localhost:27017",
            DatabaseName = "glassdeskdb"
        }));

        var officer = CreatePrincipal("off_pred", UserRole.DepartmentOfficer, "dept_ws", "Water and Sanitation");
        var httpContext = new DefaultHttpContext { User = officer };
        var controller = new PredictionsController(service, context, NullLogger<PredictionsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
            TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider())
        };

        // Index redirects DepartmentOfficer to Department view
        var indexRes = await controller.Index("synthetic", 30, 3, 4, 3, "dept_tr", null);
        var redirect = Assert.IsType<RedirectToActionResult>(indexRes);
        Assert.Equal(nameof(PredictionsController.Department), redirect.ActionName);

        // Explicit cross-department request returns ForbidResult
        var crossDeptRes = await controller.Department(30, 3, "dept_tr", null);
        Assert.IsType<ForbidResult>(crossDeptRes);

        // Own department succeeds with real provenance only
        var ownDeptRes = await controller.Department(30, 3, "dept_ws", null);
        var ownView = Assert.IsType<ViewResult>(ownDeptRes);
        var ownVm = Assert.IsType<PredictiveDashboardViewModel>(ownView.Model);
        Assert.True(ownVm.IsDepartmentOfficer);
        Assert.False(ownVm.CanSelectDataset);
        Assert.False(ownVm.CanViewHotspots);
        Assert.Equal("real", ownVm.Dataset);
        Assert.NotNull(ownVm.DemandForecast);
        Assert.NotNull(ownVm.DepartmentPerformance);
        Assert.Null(ownVm.HotspotForecast);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task PredictionsController_OfflineIdsService_ShouldRenderGracefulDegradedState()
    {
        var offlineClient = CreateHttpPredictionClient(
            new MockHttpMessageHandler((_, _) => throw new HttpRequestException("Offline")),
            baseUrl: "http://127.0.0.1:59999");
        var service = new PredictiveAnalyticsService(offlineClient, NullLogger<PredictiveAnalyticsService>.Instance);
        var context = new GlassDeskDbContext(Options.Create(new MongoDbSettings
        {
            ConnectionString = "mongodb://localhost:27017",
            DatabaseName = "glassdeskdb"
        }));

        var admin = CreatePrincipal("adm_offline", UserRole.Administrator);
        var httpContext = new DefaultHttpContext { User = admin };
        var controller = new PredictionsController(service, context, NullLogger<PredictionsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
            TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider())
        };

        var result = await controller.Index("synthetic", 30, 3, 4, 3, null, null);
        var view = Assert.IsType<ViewResult>(result);
        var vm = Assert.IsType<PredictiveDashboardViewModel>(view.Model);

        Assert.True(vm.IsServiceOffline);
        Assert.Null(vm.DemandForecast);
        Assert.Null(vm.DepartmentPerformance);
        Assert.Null(vm.HotspotForecast);
        Assert.Contains("Service Unavailable", vm.DemandErrorMessage);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task DepartmentAndSupervisorDetails_RenderDelayRiskAdvisory_WithoutMutatingComplaintRecord()
    {
        var mongoSettings = Options.Create(new MongoDbSettings
        {
            ConnectionString = "mongodb://localhost:27017",
            DatabaseName = "glassdeskdb"
        });
        var context = new GlassDeskDbContext(mongoSettings);
        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        var complaint = CreateSampleComplaint(ComplaintStatus.InProgress, dept!.Id, PriorityLevel.Normal);
        var tempRoot = Path.Combine(Path.GetTempPath(), $"GlassDesk_M5_Tests_{Guid.NewGuid():N}");
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            var fakeClient = new FakePredictionClient();
            var predictiveService = new PredictiveAnalyticsService(fakeClient, NullLogger<PredictiveAnalyticsService>.Instance);
            var loggerFactory = LoggerFactory.Create(b => { });
            var notificationService = new NotificationService(context, loggerFactory.CreateLogger<NotificationService>());
            var storageOptions = Options.Create(new EvidenceStorageSettings { RootPath = tempRoot });
            var evidenceService = new EvidenceService(context, new LocalProtectedEvidenceStorage(tempRoot), storageOptions, loggerFactory.CreateLogger<EvidenceService>());
            var dictionaryCache = new PublicComplaintDictionaryCache(TimeProvider.System);
            var workflowService = new ComplaintWorkflowService(
                context,
                loggerFactory.CreateLogger<ComplaintWorkflowService>(),
                notificationService,
                evidenceService,
                dictionaryCache);
            var slaService = new SlaService(context, loggerFactory.CreateLogger<SlaService>());

            var officer = CreatePrincipal("off_m5", UserRole.DepartmentOfficer, dept.Id, dept.Name);
            var deptHttp = new DefaultHttpContext { User = officer };
            var deptController = new DepartmentController(
                context,
                workflowService,
                loggerFactory.CreateLogger<DepartmentController>(),
                evidenceService,
                slaService,
                TimeProvider.System,
                predictiveService)
            {
                ControllerContext = new ControllerContext { HttpContext = deptHttp },
                TempData = new TempDataDictionary(deptHttp, new InMemoryTempDataProvider())
            };

            var deptResult = await deptController.Details(complaint.Id);
            var deptView = Assert.IsType<ViewResult>(deptResult);
            var deptVm = Assert.IsType<DepartmentComplaintDetailViewModel>(deptView.Model);

            Assert.NotNull(deptVm.DelayRiskCard);
            Assert.True(deptVm.DelayRiskCard!.IsEligibleForEvaluation);
            Assert.NotNull(deptVm.DelayRiskCard.Prediction);
            Assert.Equal("High", deptVm.DelayRiskCard.Prediction!.RiskTier);
            Assert.True(deptVm.DelayRiskCard.Prediction.IsAdvisory);

            // Supervisor audit detail check
            var supervisor = CreatePrincipal("sup_m5", UserRole.Supervisor);
            var supHttp = new DefaultHttpContext { User = supervisor };
            var supController = new SupervisorController(
                context,
                evidenceService,
                workflowService,
                slaService,
                TimeProvider.System,
                predictiveService)
            {
                ControllerContext = new ControllerContext { HttpContext = supHttp },
                TempData = new TempDataDictionary(supHttp, new InMemoryTempDataProvider())
            };

            var supResult = await supController.Details(complaint.Id);
            var supView = Assert.IsType<ViewResult>(supResult);
            var supVm = Assert.IsType<SupervisorComplaintAuditViewModel>(supView.Model);

            Assert.NotNull(supVm.DelayRiskCard);
            Assert.True(supVm.DelayRiskCard!.IsEligibleForEvaluation);
            Assert.Equal("real", supVm.DelayRiskCard.Prediction!.Provenance);

            // Verify persisted MongoDB complaint remained completely untouched (no official priority or status change)
            var persisted = await context.Complaints.Find(c => c.Id == complaint.Id).FirstOrDefaultAsync();
            Assert.NotNull(persisted);
            Assert.Equal(PriorityLevel.Normal, persisted!.OfficialPriority);
            Assert.Equal(ComplaintStatus.InProgress, persisted.Status);
            Assert.Equal(dept.Id, persisted.AssignedDepartmentId);
            Assert.Null(persisted.ClosedAtUtc);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PredictiveViewsAndNavigation_ShouldIncludeProvenanceAdvisoryWarningsAndOfflineChartJs()
    {
        var root = FindRepoRoot();
        var views = new[]
        {
            Path.Combine(root, "src", "GlassDesk.Web", "Views", "Predictions", "Index.cshtml"),
            Path.Combine(root, "src", "GlassDesk.Web", "Views", "Predictions", "Department.cshtml"),
            Path.Combine(root, "src", "GlassDesk.Web", "Views", "Shared", "_DelayRiskAdvisoryPartial.cshtml")
        };

        foreach (var path in views)
        {
            Assert.True(File.Exists(path), $"Missing view: {path}");
            var html = File.ReadAllText(path);
            Assert.DoesNotContain("https://cdn.", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("http://cdn.", html, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Provenance", html);
            Assert.Contains("Advisory", html);
        }

        var indexHtml = File.ReadAllText(views[0]);
        Assert.Contains("~/lib/chartjs/chart.umd.min.js", indexHtml);
        Assert.Contains("GeneratedAtUtc", indexHtml);

        var partialHtml = File.ReadAllText(views[2]);
        Assert.Contains("Never Auto-Applies", partialHtml);
        Assert.Contains("ThresholdPolicy", partialHtml);

        var layoutHtml = File.ReadAllText(Path.Combine(root, "src", "GlassDesk.Web", "Views", "Shared", "_Layout.cshtml"));
        Assert.Contains("asp-controller=\"Predictions\" asp-action=\"Department\"", layoutHtml);
        Assert.Contains("asp-controller=\"Predictions\" asp-action=\"Index\"", layoutHtml);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PredictiveDashboard_FormatPerformanceMetricValue_And_DemandTotal_ShouldMatchExpectedUiSemantics()
    {
        // 1. Citizen Satisfaction rating_1_to_5 must render "/ 5", not raw token
        Assert.Equal("4.25 / 5", PredictiveDashboardViewModel.FormatPerformanceMetricValue(4.25, "rating_1_to_5"));
        Assert.Equal("4.30 / 5", PredictiveDashboardViewModel.FormatPerformanceMetricValue(4.30, "rating_1_to_5"));

        // 2. Percentages and hours retain appropriate units; nulls render N/A
        Assert.Equal("82.50%", PredictiveDashboardViewModel.FormatPerformanceMetricValue(82.5, "%"));
        Assert.Equal("32.00 hours", PredictiveDashboardViewModel.FormatPerformanceMetricValue(32.0, "hours"));
        Assert.Equal("N/A", PredictiveDashboardViewModel.FormatPerformanceMetricValue(null, "rating_1_to_5"));

        // 3. Demand projected total aligns with sum of displayed daily forecasts
        var matchingForecast = new IdsDemandPredictionResponseDto
        {
            TotalForecastedVolume = 22.5,
            DailyForecasts = new List<IdsDailyDemandPointDto>
            {
                new() { DateUtc = "2026-12-12", PredictedComplaintCount = 10.2 },
                new() { DateUtc = "2026-12-13", PredictedComplaintCount = 12.3 }
            }
        };
        Assert.Equal(22.5, PredictiveDashboardViewModel.GetDisplayedDemandTotal(matchingForecast));

        var driftedForecast = new IdsDemandPredictionResponseDto
        {
            TotalForecastedVolume = 99.0,
            DailyForecasts = new List<IdsDailyDemandPointDto>
            {
                new() { DateUtc = "2026-12-12", PredictedComplaintCount = 10.2 },
                new() { DateUtc = "2026-12-13", PredictedComplaintCount = 12.3 }
            }
        };
        Assert.Equal(22.5, PredictiveDashboardViewModel.GetDisplayedDemandTotal(driftedForecast));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PredictiveDashboardViews_ShouldDisplayClearLabels_UnitFormatter_AndConditionalUncertaintyBands()
    {
        var root = FindRepoRoot();
        var viewPaths = new[]
        {
            Path.Combine(root, "src", "GlassDesk.Web", "Views", "Predictions", "Index.cshtml"),
            Path.Combine(root, "src", "GlassDesk.Web", "Views", "Predictions", "Department.cshtml")
        };

        foreach (var path in viewPaths)
        {
            var html = File.ReadAllText(path);
            Assert.Contains("-Day Projected Total", html);
            Assert.Contains("Forecasted Daily Complaints", html);
            Assert.Contains("const hasUncertainty =", html);
            Assert.Contains("Upper Uncertainty (P90)", html);
            Assert.Contains("Lower Uncertainty (P10)", html);
            Assert.Contains("FormatPerformanceMetricValue", html);
            Assert.Contains("GetDisplayedDemandTotal", html);
            Assert.DoesNotContain("rating_1_to_5", html);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task EvaluateActiveQueueDelayRisk_DistinguishesOverdueVsPredictedRisk_AndEnforcesOfficerIsolation()
    {
        var fixedNow = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        var fakeClient = new FakePredictionClient();
        var service = new PredictiveAnalyticsService(fakeClient, NullLogger<PredictiveAnalyticsService>.Instance, new FixedTimeProvider(fixedNow));

        // Active before deadline (future SLA deadline) in WS
        var cFutureWs = CreateSampleComplaint(ComplaintStatus.InProgress, "dept_ws", PriorityLevel.High);
        cFutureWs.PublicComplaintId = "GD-20261205-FUT1";
        cFutureWs.ResolutionSlaDeadlineUtc = fixedNow.UtcDateTime.AddHours(10);

        // Already overdue (past SLA deadline) in WS
        var cOverdueWs = CreateSampleComplaint(ComplaintStatus.VerifiedAssigned, "dept_ws", PriorityLevel.Critical);
        cOverdueWs.PublicComplaintId = "GD-20261205-OVR1";
        cOverdueWs.ResolutionSlaDeadlineUtc = fixedNow.UtcDateTime.AddHours(-6);

        // Other department (TR) - must be excluded when DeptOfficer(WS) queries
        var cOtherDept = CreateSampleComplaint(ComplaintStatus.InProgress, "dept_tr", PriorityLevel.High);
        cOtherDept.PublicComplaintId = "GD-20261205-OTR1";

        // Closed complaint - must be excluded regardless of role
        var cClosed = CreateSampleComplaint(ComplaintStatus.ResolvedCitizenConfirmed, "dept_ws", PriorityLevel.Low);
        cClosed.PublicComplaintId = "GD-20261205-CLS1";

        var list = new List<Complaint> { cFutureWs, cOverdueWs, cOtherDept, cClosed };
        var evCounts = new Dictionary<string, int>();

        var officerWs = CreatePrincipal("off_ws", UserRole.DepartmentOfficer, "dept_ws", "Water and Sanitation");
        var res = await service.EvaluateActiveQueueDelayRiskAsync(list, evCounts, "synthetic", officerWs);

        Assert.True(res.Success);
        var ov = res.Value!;
        Assert.Equal("real", ov.Provenance); // Officer coerced to real
        Assert.Equal(2, ov.TotalActiveInScopeCount);
        Assert.Equal(2, ov.EvaluatedCount);
        Assert.Equal(1, ov.AlreadyOverdueCount);
        Assert.Equal(1, ov.PredictedAtRiskBeforeDeadlineCount);
        Assert.Equal(1, ov.BeforeDeadlineHighCount);
        Assert.Equal(1, ov.OverdueHighCount);
        Assert.DoesNotContain(ov.ActiveRiskRows, r => r.PublicComplaintId == "GD-20261205-OTR1");
        Assert.DoesNotContain(ov.ActiveRiskRows, r => r.PublicComplaintId == "GD-20261205-CLS1");
        Assert.All(ov.ActiveRiskRows, r => Assert.Equal("Department", r.DetailController));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task HotspotForecast_ForwardsDepartmentFilterForAdminAndSupervisor_AndDeniesOfficer()
    {
        var fakeClient = new FakePredictionClient();
        var service = new PredictiveAnalyticsService(fakeClient, NullLogger<PredictiveAnalyticsService>.Instance);

        var admin = CreatePrincipal("adm_hs", UserRole.Administrator);
        var res = await service.GetHotspotForecastAsync(4, 5, "synthetic", null, admin, CancellationToken.None, "syn_dept_ws");
        Assert.True(res.Success);
        Assert.Equal("syn_dept_ws", fakeClient.LastHotspotRequest!.DepartmentId);
        Assert.Equal("synthetic", fakeClient.LastHotspotRequest.Dataset);

        var officer = CreatePrincipal("off_hs", UserRole.DepartmentOfficer, "dept_ws", "Water and Sanitation");
        var denied = await service.GetHotspotForecastAsync(4, 5, "real", null, officer, CancellationToken.None, "dept_ws");
        Assert.False(denied.Success);
        Assert.Contains("Unauthorized", denied.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PredictiveViews_ShouldIncludeAllFourChartCanvases_AndSlaWatchlistPartial()
    {
        var root = FindRepoRoot();
        var indexHtml = File.ReadAllText(Path.Combine(root, "src", "GlassDesk.Web", "Views", "Predictions", "Index.cshtml"));
        var deptHtml = File.ReadAllText(Path.Combine(root, "src", "GlassDesk.Web", "Views", "Predictions", "Department.cshtml"));
        var slaHtml = File.ReadAllText(Path.Combine(root, "src", "GlassDesk.Web", "Views", "Shared", "_SlaRiskDashboardSectionPartial.cshtml"));

        Assert.Contains("demandForecastChart", indexHtml);
        Assert.Contains("slaDelayRiskChart", indexHtml);
        Assert.Contains("deptPerfIndicatorsChart", indexHtml);
        Assert.Contains("deptComparisonChart", indexHtml);
        Assert.Contains("hotspotForecastChart", indexHtml);
        Assert.Contains("_SlaRiskDashboardSectionPartial", indexHtml);
        Assert.Contains("Historical Daily Complaints", indexHtml);

        Assert.Contains("deptDemandForecastChart", deptHtml);
        Assert.Contains("slaDelayRiskChart", deptHtml);
        Assert.Contains("deptPerfIndicatorsChart", deptHtml);
        Assert.Contains("_SlaRiskDashboardSectionPartial", deptHtml);

        Assert.Contains("Not Overdue", slaHtml);
        Assert.Contains("Already Overdue", slaHtml);
        Assert.Contains("Not Yet Overdue (Predicted)", indexHtml);
        Assert.Contains("Not Yet Overdue (Predicted)", deptHtml);
        Assert.Contains("slaDelayRiskChart", slaHtml);
        Assert.DoesNotContain("https://cdn.", slaHtml, StringComparison.OrdinalIgnoreCase);
    }
}

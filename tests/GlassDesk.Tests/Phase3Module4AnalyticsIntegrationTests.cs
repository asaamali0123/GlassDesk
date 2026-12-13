using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace GlassDesk.Tests;

public class Phase3Module4AnalyticsIntegrationTests
{
    private const string TestApiKey = "test_python_api_key_32chars_len_01";

    private sealed class MockHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handlerFunc;

        public MockHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handlerFunc)
        {
            _handlerFunc = handlerFunc;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(_handlerFunc(request));
        }
    }

    private sealed class FakeIdsAnalyticsClient : IIdsAnalyticsClient
    {
        private readonly WorkflowResult<IdsAnalyticsReportDto> _responseToReturn;

        public FakeIdsAnalyticsClient(WorkflowResult<IdsAnalyticsReportDto> responseToReturn)
        {
            _responseToReturn = responseToReturn;
        }

        public Task<WorkflowResult<IdsAnalyticsReportDto>> GetDescriptiveReportAsync(
            IdsAnalyticsQueryRequest request,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_responseToReturn);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task IdsAnalyticsClient_UnconfiguredSettings_ShouldFailClosed()
    {
        var options = Options.Create(new IdsAnalyticsClientSettings { ApiKey = string.Empty, BaseUrl = "http://localhost:8001" });
        var logger = LoggerFactory.Create(b => { }).CreateLogger<IdsAnalyticsClient>();
        var httpClient = new HttpClient(new MockHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));

        var client = new IdsAnalyticsClient(httpClient, options, logger);
        var result = await client.GetDescriptiveReportAsync(new IdsAnalyticsQueryRequest());

        Assert.False(result.Success);
        Assert.Contains("not configured", result.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task IdsAnalyticsClient_Http401Or503_ShouldReturnFailure()
    {
        var options = Options.Create(new IdsAnalyticsClientSettings { ApiKey = TestApiKey, BaseUrl = "http://localhost:8001" });
        var logger = LoggerFactory.Create(b => { }).CreateLogger<IdsAnalyticsClient>();
        var httpClient = new HttpClient(new MockHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));

        var client = new IdsAnalyticsClient(httpClient, options, logger);
        var result = await client.GetDescriptiveReportAsync(new IdsAnalyticsQueryRequest());

        Assert.False(result.Success);
        Assert.Contains("Unauthorized", result.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task IdsAnalyticsClient_SuccessfulResponse_ShouldDeserializeCorrectly()
    {
        var options = Options.Create(new IdsAnalyticsClientSettings { ApiKey = TestApiKey, BaseUrl = "http://localhost:8001" });
        var logger = LoggerFactory.Create(b => { }).CreateLogger<IdsAnalyticsClient>();

        var sampleReport = new IdsAnalyticsReportDto
        {
            IsSynthetic = false,
            SourceDataset = "real",
            SchemaVersion = "1.0.0",
            TotalRecordsEvaluated = 42
        };

        var json = JsonSerializer.Serialize(sampleReport);
        var httpClient = new HttpClient(new MockHttpMessageHandler(req =>
        {
            Assert.Equal(TestApiKey, req.Headers.GetValues(IdsAnalyticsClient.InboundApiKeyHeader).First());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }));

        var client = new IdsAnalyticsClient(httpClient, options, logger);
        var result = await client.GetDescriptiveReportAsync(new IdsAnalyticsQueryRequest());

        Assert.True(result.Success);
        Assert.NotNull(result.Value);
        Assert.Equal(42, result.Value!.TotalRecordsEvaluated);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task OrchestrationService_Administrator_ShouldRetainCompositeScore()
    {
        var sampleReport = new IdsAnalyticsReportDto
        {
            OverallCompositeScore = new IdsCompositeScoreDto { Score = 88.5, IsSufficientCoverage = true, StatusLabel = "Excellent" },
            Departments = new List<IdsDepartmentPerformanceDto>
            {
                new() { DepartmentId = "dept_1", DepartmentName = "Water", CompositeScore = new IdsCompositeScoreDto { Score = 90.0, IsSufficientCoverage = true } }
            }
        };

        var fakeClient = new FakeIdsAnalyticsClient(WorkflowResult<IdsAnalyticsReportDto>.Ok(sampleReport));
        var logger = LoggerFactory.Create(b => { }).CreateLogger<AnalyticsOrchestrationService>();
        var service = new AnalyticsOrchestrationService(fakeClient, logger);

        var adminPrincipal = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "admin_id"),
            new Claim(ClaimTypes.Role, UserRole.Administrator.ToString())
        }, "TestAuth"));

        var result = await service.GetRoleAuthorizedReportAsync(new IdsAnalyticsQueryRequest(), adminPrincipal);

        Assert.True(result.Success);
        Assert.NotNull(result.Value!.OverallCompositeScore);
        Assert.Equal(88.5, result.Value.OverallCompositeScore!.Score);
        Assert.NotNull(result.Value.Departments[0].CompositeScore);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task OrchestrationService_SupervisorAndOfficer_ShouldStripCompositeScores()
    {
        var sampleReport = new IdsAnalyticsReportDto
        {
            OverallCompositeScore = new IdsCompositeScoreDto { Score = 88.5, IsSufficientCoverage = true, StatusLabel = "Excellent" },
            Departments = new List<IdsDepartmentPerformanceDto>
            {
                new() { DepartmentId = "dept_1", DepartmentName = "Water", DepartmentCode = "WS", CompositeScore = new IdsCompositeScoreDto { Score = 90.0, IsSufficientCoverage = true } },
                new() { DepartmentId = "dept_2", DepartmentName = "Roads", DepartmentCode = "TR", CompositeScore = new IdsCompositeScoreDto { Score = 85.0, IsSufficientCoverage = true } }
            }
        };

        var fakeClient = new FakeIdsAnalyticsClient(WorkflowResult<IdsAnalyticsReportDto>.Ok(sampleReport));
        var logger = LoggerFactory.Create(b => { }).CreateLogger<AnalyticsOrchestrationService>();
        var service = new AnalyticsOrchestrationService(fakeClient, logger);

        // Test Supervisor (sees cross-department but zero composite scores)
        var supervisorPrincipal = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "sup_id"),
            new Claim(ClaimTypes.Role, UserRole.Supervisor.ToString())
        }, "TestAuth"));

        var supResult = await service.GetRoleAuthorizedReportAsync(new IdsAnalyticsQueryRequest(), supervisorPrincipal);

        Assert.True(supResult.Success);
        Assert.Null(supResult.Value!.OverallCompositeScore);
        Assert.Null(supResult.Value.Departments[0].CompositeScore);
        Assert.Equal(2, supResult.Value.Departments.Count);

        // Test Department Officer (scoped to own department only + zero composite scores)
        var officerPrincipal = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "off_id"),
            new Claim(ClaimTypes.Role, UserRole.DepartmentOfficer.ToString()),
            new Claim("DepartmentId", "dept_1"),
            new Claim("DepartmentCode", "WS")
        }, "TestAuth"));

        var offResult = await service.GetRoleAuthorizedReportAsync(new IdsAnalyticsQueryRequest(), officerPrincipal);

        Assert.True(offResult.Success);
        Assert.Null(offResult.Value!.OverallCompositeScore);
        Assert.Single(offResult.Value.Departments);
        Assert.Equal("dept_1", offResult.Value.Departments[0].DepartmentId);
        Assert.Null(offResult.Value.Departments[0].CompositeScore);
    }
}
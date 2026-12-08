using System.Security.Claims;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace GlassDesk.Web.Services.Implementations;

public class AnalyticsOrchestrationService : IAnalyticsOrchestrationService
{
    private readonly IIdsAnalyticsClient _client;
    private readonly ILogger<AnalyticsOrchestrationService> _logger;

    public AnalyticsOrchestrationService(
        IIdsAnalyticsClient client,
        ILogger<AnalyticsOrchestrationService> logger)
    {
        _client = client;
        _logger = logger;
    }

    public async Task<WorkflowResult<IdsAnalyticsReportDto>> GetRoleAuthorizedReportAsync(
        IdsAnalyticsQueryRequest query,
        ClaimsPrincipal? user,
        CancellationToken cancellationToken = default)
    {
        var isPublic = user == null || user.Identity?.IsAuthenticated != true;
        var isAdmin = user != null && user.IsInRole(UserRole.Administrator.ToString());
        var isSupervisor = user != null && user.IsInRole(UserRole.Supervisor.ToString());
        var isDeptOfficer = user != null && user.IsInRole(UserRole.DepartmentOfficer.ToString());

        // 1. Dataset Provenance Authorization
        // Only Administrator may query the synthetic benchmark dataset; all others are strictly forced to "real"
        var effectiveDataset = (isAdmin && query.Dataset.Equals("synthetic", StringComparison.OrdinalIgnoreCase))
            ? "synthetic"
            : "real";

        // 2. Department Scoping Enforcement
        string? effectiveDeptId = null;
        if (isDeptOfficer)
        {
            effectiveDeptId = user?.FindFirstValue("DepartmentId");
            if (string.IsNullOrWhiteSpace(effectiveDeptId))
            {
                _logger.LogWarning("Analytics access rejected: DepartmentOfficer lacks DepartmentId claim.");
                return WorkflowResult<IdsAnalyticsReportDto>.Fail(
                    "Unauthorized: Your account is not assigned to any municipal department.");
            }
        }
        else if (isAdmin || isSupervisor)
        {
            // Administrator and Supervisor can view all or filter by a specific department
            effectiveDeptId = string.IsNullOrWhiteSpace(query.DepartmentId) ? null : query.DepartmentId.Trim();
        }

        // 3. Construct authorized outbound query
        var authorizedRequest = new IdsAnalyticsQueryRequest(
            Dataset: effectiveDataset,
            FromUtc: query.FromUtc,
            ToUtc: query.ToUtc,
            AsOfUtc: query.AsOfUtc,
            DepartmentId: effectiveDeptId,
            MinSampleThreshold: query.MinSampleThreshold > 0 ? query.MinSampleThreshold : 5
        );

        var clientResult = await _client.GetDescriptiveReportAsync(authorizedRequest, cancellationToken);
        if (!clientResult.Success || clientResult.Value == null)
        {
            return clientResult;
        }

        var report = clientResult.Value;

        // 4. Role-Based Composite Score and Detail Stripping
        if (isAdmin)
        {
            // Administrator receives full report including composite scores (if coverage complete)
            return WorkflowResult<IdsAnalyticsReportDto>.Ok(report);
        }

        // Public, Department Officer, and Supervisor MUST NOT receive the weighted composite score
        var scrubbedOverall = (IdsCompositeScoreDto?)null;
        var scrubbedDepts = report.Departments.Select(d => d with
        {
            CompositeScore = null
        }).ToList();

        // If Department Officer, filter the department array to own department only
        if (isDeptOfficer)
        {
            scrubbedDepts = scrubbedDepts
                .Where(d => d.DepartmentId.Equals(effectiveDeptId, StringComparison.OrdinalIgnoreCase) ||
                            d.DepartmentCode.Equals(user?.FindFirstValue("DepartmentCode"), StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var scrubbedReport = report with
        {
            OverallCompositeScore = scrubbedOverall,
            Departments = scrubbedDepts
        };

        return WorkflowResult<IdsAnalyticsReportDto>.Ok(scrubbedReport);
    }
}
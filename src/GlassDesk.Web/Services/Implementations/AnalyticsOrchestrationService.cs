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

        var effectiveDataset = (isAdmin && query.Dataset.Equals("synthetic", StringComparison.OrdinalIgnoreCase))
            ? "synthetic"
            : "real";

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
            effectiveDeptId = string.IsNullOrWhiteSpace(query.DepartmentId) ? null : query.DepartmentId.Trim();
        }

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

        if (isAdmin)
        {
            return WorkflowResult<IdsAnalyticsReportDto>.Ok(report);
        }

        var scrubbedOverall = (IdsCompositeScoreDto?)null;
        var scrubbedDepts = report.Departments.Select(d => d with
        {
            CompositeScore = null
        }).ToList();

        if (isDeptOfficer)
        {
            var officerDeptName = user?.FindFirstValue("DepartmentName");
            var officerDeptCode = user?.FindFirstValue("DepartmentCode");

            scrubbedDepts = scrubbedDepts
                .Where(d =>
                    (!string.IsNullOrEmpty(effectiveDeptId) && d.DepartmentId.Equals(effectiveDeptId, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(officerDeptCode) && d.DepartmentCode.Equals(officerDeptCode, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(officerDeptName) && d.DepartmentName.Equals(officerDeptName, StringComparison.OrdinalIgnoreCase)))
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

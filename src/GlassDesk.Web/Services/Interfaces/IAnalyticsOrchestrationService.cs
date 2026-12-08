using System.Security.Claims;
using GlassDesk.Web.Models.Dtos;

namespace GlassDesk.Web.Services.Interfaces;

public interface IAnalyticsOrchestrationService
{
	/// <summary>
	/// Evaluates caller role, enforces department scoping and composite-score stripping,
	/// calls IIdsAnalyticsClient, and returns role-authorized descriptive analytics.
	/// </summary>
	Task<WorkflowResult<IdsAnalyticsReportDto>> GetRoleAuthorizedReportAsync(
		IdsAnalyticsQueryRequest query,
		ClaimsPrincipal? user,
		CancellationToken cancellationToken = default);
}
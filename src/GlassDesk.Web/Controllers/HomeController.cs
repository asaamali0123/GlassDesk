using System.Diagnostics;
using GlassDesk.Web.Models;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GlassDesk.Web.Controllers;

public class HomeController : Controller
{
    private readonly IComplaintWorkflowService? _workflowService;
    private readonly IAnalyticsOrchestrationService? _analyticsOrchestration;
    private readonly ILogger<HomeController> _logger;

    public HomeController(
        IComplaintWorkflowService? workflowService = null,
        IAnalyticsOrchestrationService? analyticsOrchestration = null,
        ILogger<HomeController> logger = null!)
    {
        _workflowService = workflowService;
        _analyticsOrchestration = analyticsOrchestration;
        _logger = logger;
    }

    [AllowAnonymous]
    public async Task<IActionResult> Index()
    {
        var model = new HomeDashboardViewModel();

        // 1. Core Workflow Snapshot Metrics
        if (_workflowService != null)
        {
            try
            {
                var stats = await _workflowService.GetPublicDashboardStatsAsync();
                model.TotalComplaints = stats.TotalComplaints;
                model.ResolvedComplaints = stats.ResolvedComplaints;
                model.TotalFeedbackResponses = stats.TotalFeedbackResponses;
                model.AverageRating = stats.AverageRating;
                model.PositiveRatingCount = stats.PositiveRatingCount;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load workflow stats for public dashboard.");
            }
        }

        // 2. Python IDS Public Indicators, Trends & Anonymized Area Summaries
        if (_analyticsOrchestration != null)
        {
            try
            {
                var query = new IdsAnalyticsQueryRequest(Dataset: "real", MinSampleThreshold: 5);
                var reportResult = await _analyticsOrchestration.GetRoleAuthorizedReportAsync(query, User);
                if (reportResult.Success && reportResult.Value != null)
                {
                    model.PublicIndicators = reportResult.Value.OverallIndicators;
                    model.PublicMonthlyTrends = reportResult.Value.MonthlyTrends ?? new List<IdsPeriodTrendBucketDto>();
                    model.PublicAreaSummaries = reportResult.Value.AreaSummaries ?? new List<IdsAreaSummaryDto>();
                    model.MinSampleThreshold = reportResult.Value.MinSampleThreshold;
                    model.IsAnalyticsOnline = true;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Python IDS analytics service offline or unreachable during public dashboard load.");
                model.IsAnalyticsOnline = false;
            }
        }

        return View(model);
    }

    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> Track(string? id, [FromServices] IPublicLookupService? publicLookupService)
    {
        var viewModel = new PublicLookupViewModel
        {
            QueryPublicId = id?.Trim(),
            HasSearched = !string.IsNullOrWhiteSpace(id)
        };

        if (viewModel.HasSearched && publicLookupService != null)
        {
            var clientIp = HttpContext?.Connection?.RemoteIpAddress?.ToString();
            var result = await publicLookupService.LookupByPublicIdAsync(id!, clientIp);
            if (result.Success)
            {
                viewModel.Result = result.Value;
            }
            else
            {
                viewModel.ErrorMessage = result.ErrorMessage;
            }
        }

        return View(viewModel);
    }

    [AllowAnonymous]
    [HttpGet]
    public IActionResult About()
    {
        return View();
    }

    [AllowAnonymous]
    [HttpGet]
    public IActionResult Privacy()
    {
        return View();
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}
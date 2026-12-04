using System.Diagnostics;
using GlassDesk.Web.Models;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace GlassDesk.Web.Controllers;

public class HomeController : Controller
{
    private readonly IComplaintWorkflowService? _workflowService;

    public HomeController(IComplaintWorkflowService? workflowService = null)
    {
        _workflowService = workflowService;
    }

    public async Task<IActionResult> Index()
    {
        var model = new HomeDashboardViewModel();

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
            catch
            {
                // Keep home page resilient even if MongoDB is temporarily unavailable
            }
        }

        return View(model);
    }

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
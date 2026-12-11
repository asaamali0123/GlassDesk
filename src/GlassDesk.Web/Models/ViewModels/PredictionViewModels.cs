using GlassDesk.Web.Models.Dtos;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace GlassDesk.Web.Models.ViewModels;

public class PredictiveDashboardViewModel
{
    public string Dataset { get; set; } = "real";
    public int HorizonDays { get; set; } = 30;
    public int HorizonPeriods { get; set; } = 3;
    public int HorizonWeeks { get; set; } = 4;
    public int TopK { get; set; } = 3;
    public string? SelectedDepartmentId { get; set; }
    public string SelectedDepartmentName { get; set; } = "All 5 Departments";
    public string? SelectedCategoryId { get; set; }

    public bool CanSelectDataset { get; set; }
    public bool CanFilterAllDepartments { get; set; }
    public bool CanViewHotspots { get; set; }
    public bool IsAdmin { get; set; }
    public bool IsSupervisor { get; set; }
    public bool IsDepartmentOfficer { get; set; }
    public string UserDepartmentName { get; set; } = string.Empty;

    public List<SelectListItem> DepartmentOptions { get; set; } = new();
    public List<SelectListItem> CategoryOptions { get; set; } = new();

    public IdsDemandPredictionResponseDto? DemandForecast { get; set; }
    public IdsDepartmentPerformancePredictionResponseDto? DepartmentPerformance { get; set; }
    public IdsHotspotPredictionResponseDto? HotspotForecast { get; set; }
    public DelayRiskDashboardOverviewViewModel? DelayRiskOverview { get; set; }

    public string? DemandErrorMessage { get; set; }
    public string? PerformanceErrorMessage { get; set; }
    public string? HotspotErrorMessage { get; set; }
    public string? DelayRiskErrorMessage { get; set; }
    public bool IsServiceOffline { get; set; }

    public static string FormatPerformanceMetricValue(double? value, string? unit)
    {
        if (!value.HasValue)
        {
            return "N/A";
        }

        var normalizedUnit = unit?.Trim() ?? string.Empty;
        return normalizedUnit.ToLowerInvariant() switch
        {
            "rating_1_to_5" => $"{value.Value:F2} / 5",
            "%" => $"{value.Value:F2}%",
            "" => $"{value.Value:F2}",
            _ => $"{value.Value:F2} {normalizedUnit}"
        };
    }

    public static double GetDisplayedDemandTotal(IdsDemandPredictionResponseDto? forecast)
    {
        if (forecast == null)
        {
            return 0;
        }

        if (forecast.DailyForecasts.Count > 0)
        {
            var dailySum = Math.Round(forecast.DailyForecasts.Sum(p => p.PredictedComplaintCount), 1);
            return Math.Abs(forecast.TotalForecastedVolume - dailySum) > 0.11
                ? dailySum
                : forecast.TotalForecastedVolume;
        }

        return forecast.TotalForecastedVolume;
    }
}

public class ComplaintDelayRiskCardViewModel
{
    public bool IsEligibleForEvaluation { get; set; }
    public string IneligibleReason { get; set; } = string.Empty;
    public IdsDelayRiskPredictionResponseDto? Prediction { get; set; }
    public string? ErrorMessage { get; set; }
    public bool IsServiceOffline { get; set; }
}

public class ActiveComplaintDelayRiskRowViewModel
{
    public string PublicComplaintId { get; set; } = string.Empty;
    public string ComplaintId { get; set; } = string.Empty;
    public string DepartmentName { get; set; } = string.Empty;
    public string ApproximateArea { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string StatusLabel { get; set; } = string.Empty;
    public string OfficialPriorityLabel { get; set; } = string.Empty;
    public DateTime? ResolutionSlaDeadlineUtc { get; set; }
    public bool IsAlreadyOverdue { get; set; }
    public string TimeStateLabel { get; set; } = string.Empty;
    public double BreachProbability { get; set; }
    public string RiskTier { get; set; } = "Low";
    public string DisplayBadge { get; set; } = string.Empty;
    public List<string> ContributingFactors { get; set; } = new();
    public string Provenance { get; set; } = "real";
    public string? DetailController { get; set; }
}

public class DelayRiskDashboardOverviewViewModel
{
    public int TotalActiveInScopeCount { get; set; }
    public int EvaluatedCount { get; set; }
    public int AlreadyOverdueCount { get; set; }
    public int PredictedAtRiskBeforeDeadlineCount { get; set; }
    public int HighRiskCount { get; set; }
    public int MediumRiskCount { get; set; }
    public int LowRiskCount { get; set; }
    public int BeforeDeadlineLowCount { get; set; }
    public int BeforeDeadlineMediumCount { get; set; }
    public int BeforeDeadlineHighCount { get; set; }
    public int OverdueLowCount { get; set; }
    public int OverdueMediumCount { get; set; }
    public int OverdueHighCount { get; set; }
    public string Provenance { get; set; } = "real";
    public string ModelName { get; set; } = string.Empty;
    public string ModelVersion { get; set; } = string.Empty;
    public string DatasetVersion { get; set; } = string.Empty;
    public string ReadinessStatus { get; set; } = string.Empty;
    public double? EvaluationPrAuc { get; set; }
    public DateTime? GeneratedAtUtc { get; set; }
    public string ThresholdPolicy { get; set; } = "Low (<35%), Medium (35% to <70%), High (>=70%)";
    public string Limitations { get; set; } = "Advisory predicted breach risk is kept separate from confirmed SLA breaches; never mutates official priority or workflow.";
    public List<ActiveComplaintDelayRiskRowViewModel> ActiveRiskRows { get; set; } = new();
}

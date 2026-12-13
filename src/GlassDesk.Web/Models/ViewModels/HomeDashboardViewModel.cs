using GlassDesk.Web.Models.Dtos;

namespace GlassDesk.Web.Models.ViewModels;

public class HomeDashboardViewModel
{
    public int TotalComplaints { get; set; }
    public int ResolvedComplaints { get; set; }
    public int TotalFeedbackResponses { get; set; }
    public double AverageRating { get; set; }
    public int PositiveRatingCount { get; set; }

    public int PositivePercentage => TotalFeedbackResponses > 0
        ? (int)Math.Round((PositiveRatingCount * 100.0) / TotalFeedbackResponses)
        : 0;

    public IdsSevenIndicatorsDto? PublicIndicators { get; set; }
    public List<IdsPeriodTrendBucketDto> PublicMonthlyTrends { get; set; } = new();
    public List<IdsAreaSummaryDto> PublicAreaSummaries { get; set; } = new();
    public int MinSampleThreshold { get; set; } = 5;
    public bool IsAnalyticsOnline { get; set; }
}
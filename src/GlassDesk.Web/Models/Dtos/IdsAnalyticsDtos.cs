using System.Text.Json.Serialization;

namespace GlassDesk.Web.Models.Dtos;

public record IdsAnalyticsQueryRequest(
    string Dataset = "real",
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    DateTime? AsOfUtc = null,
    string? DepartmentId = null,
    int MinSampleThreshold = 5
);

public record IdsIndicatorMetricDto
{
    [JsonPropertyName("key")]
    public string Key { get; init; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; init; } = string.Empty;

    [JsonPropertyName("weight_pct")]
    public int WeightPct { get; init; }

    [JsonPropertyName("value")]
    public double? Value { get; init; }

    [JsonPropertyName("unit")]
    public string Unit { get; init; } = "%";

    [JsonPropertyName("numerator")]
    public double? Numerator { get; init; }

    [JsonPropertyName("denominator")]
    public int Denominator { get; init; }

    [JsonPropertyName("sample_count")]
    public int SampleCount { get; init; }

    [JsonPropertyName("min_sample_threshold")]
    public int MinSampleThreshold { get; init; } = 5;

    [JsonPropertyName("is_sufficient")]
    public bool IsSufficient { get; init; }

    [JsonPropertyName("normalized_score")]
    public double? NormalizedScore { get; init; }

    [JsonPropertyName("display_value")]
    public string DisplayValue { get; init; } = string.Empty;
}

public record IdsResolutionTimeDetailDto
{
    [JsonPropertyName("median_hours")]
    public double? MedianHours { get; init; }

    [JsonPropertyName("p90_hours")]
    public double? P90Hours { get; init; }

    [JsonPropertyName("average_hours")]
    public double? AverageHours { get; init; }

    [JsonPropertyName("sample_count")]
    public int SampleCount { get; init; }

    [JsonPropertyName("excluded_invalid_count")]
    public int ExcludedInvalidCount { get; init; }
}

public record IdsSatisfactionDetailDto
{
    [JsonPropertyName("average_rating")]
    public double? AverageRating { get; init; }

    [JsonPropertyName("response_count")]
    public int ResponseCount { get; init; }

    [JsonPropertyName("eligible_closed_count")]
    public int EligibleClosedCount { get; init; }

    [JsonPropertyName("response_rate_pct")]
    public double? ResponseRatePct { get; init; }

    [JsonPropertyName("missing_rating_count")]
    public int MissingRatingCount { get; init; }

    [JsonPropertyName("excluded_invalid_rating_count")]
    public int ExcludedInvalidRatingCount { get; init; }
}

public record IdsOverdueDetailDto
{
    [JsonPropertyName("active_assigned_count")]
    public int ActiveAssignedCount { get; init; }

    [JsonPropertyName("overdue_count")]
    public int OverdueCount { get; init; }

    [JsonPropertyName("ack_overdue_count")]
    public int AckOverdueCount { get; init; }

    [JsonPropertyName("resolution_overdue_count")]
    public int ResolutionOverdueCount { get; init; }

    [JsonPropertyName("overdue_pct")]
    public double? OverduePct { get; init; }
}

public record IdsWorkloadDetailDto
{
    [JsonPropertyName("eligible_active_ack_count")]
    public int EligibleActiveAckCount { get; init; }

    [JsonPropertyName("compliant_ack_count")]
    public int CompliantAckCount { get; init; }

    [JsonPropertyName("overdue_ack_count")]
    public int OverdueAckCount { get; init; }

    [JsonPropertyName("excluded_pending_within_sla_count")]
    public int ExcludedPendingWithinSlaCount { get; init; }

    [JsonPropertyName("excluded_indeterminable_count")]
    public int ExcludedIndeterminableCount { get; init; }

    [JsonPropertyName("active_backlog_count")]
    public int ActiveBacklogCount { get; init; }

    [JsonPropertyName("compliance_rate_pct")]
    public double? ComplianceRatePct { get; init; }
}

public record IdsSevenIndicatorsDto
{
    [JsonPropertyName("resolution_rate")]
    public IdsIndicatorMetricDto ResolutionRate { get; init; } = new();

    [JsonPropertyName("on_time_resolution_rate")]
    public IdsIndicatorMetricDto OnTimeResolutionRate { get; init; } = new();

    [JsonPropertyName("resolution_time")]
    public IdsIndicatorMetricDto ResolutionTime { get; init; } = new();

    [JsonPropertyName("overdue_percentage")]
    public IdsIndicatorMetricDto OverduePercentage { get; init; } = new();

    [JsonPropertyName("reopening_rate")]
    public IdsIndicatorMetricDto ReopeningRate { get; init; } = new();

    [JsonPropertyName("citizen_satisfaction")]
    public IdsIndicatorMetricDto CitizenSatisfaction { get; init; } = new();

    [JsonPropertyName("workload_management")]
    public IdsIndicatorMetricDto WorkloadManagement { get; init; } = new();

    [JsonPropertyName("resolution_time_detail")]
    public IdsResolutionTimeDetailDto ResolutionTimeDetail { get; init; } = new();

    [JsonPropertyName("satisfaction_detail")]
    public IdsSatisfactionDetailDto SatisfactionDetail { get; init; } = new();

    [JsonPropertyName("overdue_detail")]
    public IdsOverdueDetailDto OverdueDetail { get; init; } = new();

    [JsonPropertyName("workload_detail")]
    public IdsWorkloadDetailDto WorkloadDetail { get; init; } = new();
}

public record IdsCompositeScoreDto
{
    [JsonPropertyName("score")]
    public double? Score { get; init; }

    [JsonPropertyName("covered_indicators")]
    public int CoveredIndicators { get; init; }

    [JsonPropertyName("total_indicators")]
    public int TotalIndicators { get; init; } = 7;

    [JsonPropertyName("is_sufficient_coverage")]
    public bool IsSufficientCoverage { get; init; }

    [JsonPropertyName("status_label")]
    public string StatusLabel { get; init; } = string.Empty;
}

public record IdsDepartmentPerformanceDto
{
    [JsonPropertyName("department_id")]
    public string DepartmentId { get; init; } = string.Empty;

    [JsonPropertyName("department_name")]
    public string DepartmentName { get; init; } = string.Empty;

    [JsonPropertyName("department_code")]
    public string DepartmentCode { get; init; } = string.Empty;

    [JsonPropertyName("total_complaints")]
    public int TotalComplaints { get; init; }

    [JsonPropertyName("confirmed_or_upheld_count")]
    public int ConfirmedOrUpheldCount { get; init; }

    [JsonPropertyName("auto_closed_count")]
    public int AutoClosedCount { get; init; }

    [JsonPropertyName("cancelled_count")]
    public int CancelledCount { get; init; }

    [JsonPropertyName("active_assigned_count")]
    public int ActiveAssignedCount { get; init; }

    [JsonPropertyName("indicators")]
    public IdsSevenIndicatorsDto Indicators { get; init; } = new();

    [JsonPropertyName("composite_score")]
    public IdsCompositeScoreDto? CompositeScore { get; init; }
}

public record IdsPeriodTrendBucketDto
{
    [JsonPropertyName("period_label")]
    public string PeriodLabel { get; init; } = string.Empty;

    [JsonPropertyName("period_type")]
    public string PeriodType { get; init; } = string.Empty;

    [JsonPropertyName("total_received")]
    public int TotalReceived { get; init; }

    [JsonPropertyName("confirmed_or_upheld_count")]
    public int ConfirmedOrUpheldCount { get; init; }

    [JsonPropertyName("auto_closed_count")]
    public int AutoClosedCount { get; init; }

    [JsonPropertyName("cancelled_count")]
    public int CancelledCount { get; init; }

    [JsonPropertyName("active_open_count")]
    public int ActiveOpenCount { get; init; }

    [JsonPropertyName("resolution_rate_pct")]
    public double? ResolutionRatePct { get; init; }

    [JsonPropertyName("on_time_resolution_rate_pct")]
    public double? OnTimeResolutionRatePct { get; init; }

    [JsonPropertyName("median_resolution_hours")]
    public double? MedianResolutionHours { get; init; }

    [JsonPropertyName("p90_resolution_hours")]
    public double? P90ResolutionHours { get; init; }

    [JsonPropertyName("reopening_rate_pct")]
    public double? ReopeningRatePct { get; init; }
}

public record IdsCategoryTrendDto
{
    [JsonPropertyName("category_id")]
    public string CategoryId { get; init; } = string.Empty;

    [JsonPropertyName("category_name")]
    public string CategoryName { get; init; } = string.Empty;

    [JsonPropertyName("department_id")]
    public string DepartmentId { get; init; } = string.Empty;

    [JsonPropertyName("department_name")]
    public string DepartmentName { get; init; } = string.Empty;

    [JsonPropertyName("total_complaints")]
    public int TotalComplaints { get; init; }

    [JsonPropertyName("confirmed_or_upheld_count")]
    public int ConfirmedOrUpheldCount { get; init; }

    [JsonPropertyName("auto_closed_count")]
    public int AutoClosedCount { get; init; }

    [JsonPropertyName("active_open_count")]
    public int ActiveOpenCount { get; init; }

    [JsonPropertyName("median_resolution_hours")]
    public double? MedianResolutionHours { get; init; }
}

public record IdsStatusDistributionItemDto
{
    [JsonPropertyName("status_code")]
    public int StatusCode { get; init; }

    [JsonPropertyName("status_name")]
    public string StatusName { get; init; } = string.Empty;

    [JsonPropertyName("count")]
    public int Count { get; init; }

    [JsonPropertyName("percentage")]
    public double Percentage { get; init; }
}

public record IdsSlaPatternRowDto
{
    [JsonPropertyName("group_name")]
    public string GroupName { get; init; } = string.Empty;

    [JsonPropertyName("total_cases")]
    public int TotalCases { get; init; }

    [JsonPropertyName("ack_eligible_count")]
    public int AckEligibleCount { get; init; }

    [JsonPropertyName("ack_compliance_pct")]
    public double? AckCompliancePct { get; init; }

    [JsonPropertyName("resolution_eligible_count")]
    public int ResolutionEligibleCount { get; init; }

    [JsonPropertyName("resolution_compliance_pct")]
    public double? ResolutionCompliancePct { get; init; }

    [JsonPropertyName("median_resolution_hours")]
    public double? MedianResolutionHours { get; init; }

    [JsonPropertyName("p90_resolution_hours")]
    public double? P90ResolutionHours { get; init; }
}

public record IdsAreaSummaryDto
{
    [JsonPropertyName("approximate_area")]
    public string ApproximateArea { get; init; } = string.Empty;

    [JsonPropertyName("total_complaints")]
    public int TotalComplaints { get; init; }

    [JsonPropertyName("active_open_count")]
    public int ActiveOpenCount { get; init; }

    [JsonPropertyName("suppressed")]
    public bool Suppressed { get; init; }
}

public record IdsAnalyticsReportDto
{
    [JsonPropertyName("is_synthetic")]
    public bool IsSynthetic { get; init; }

    [JsonPropertyName("source_dataset")]
    public string SourceDataset { get; init; } = string.Empty;

    [JsonPropertyName("dataset_version")]
    public string DatasetVersion { get; init; } = string.Empty;

    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; init; } = string.Empty;

    [JsonPropertyName("generated_at_utc")]
    public DateTime GeneratedAtUtc { get; init; }

    [JsonPropertyName("as_of_utc")]
    public DateTime AsOfUtc { get; init; }

    [JsonPropertyName("from_utc")]
    public DateTime? FromUtc { get; init; }

    [JsonPropertyName("to_utc")]
    public DateTime? ToUtc { get; init; }

    [JsonPropertyName("department_filter_id")]
    public string? DepartmentFilterId { get; init; }

    [JsonPropertyName("min_sample_threshold")]
    public int MinSampleThreshold { get; init; } = 5;

    [JsonPropertyName("total_records_evaluated")]
    public int TotalRecordsEvaluated { get; init; }

    [JsonPropertyName("overall_indicators")]
    public IdsSevenIndicatorsDto OverallIndicators { get; init; } = new();

    [JsonPropertyName("overall_composite_score")]
    public IdsCompositeScoreDto? OverallCompositeScore { get; init; }

    [JsonPropertyName("departments")]
    public List<IdsDepartmentPerformanceDto> Departments { get; init; } = new();

    [JsonPropertyName("monthly_trends")]
    public List<IdsPeriodTrendBucketDto> MonthlyTrends { get; init; } = new();

    [JsonPropertyName("quarterly_trends")]
    public List<IdsPeriodTrendBucketDto> QuarterlyTrends { get; init; } = new();

    [JsonPropertyName("category_trends")]
    public List<IdsCategoryTrendDto> CategoryTrends { get; init; } = new();

    [JsonPropertyName("status_distribution")]
    public List<IdsStatusDistributionItemDto> StatusDistribution { get; init; } = new();

    [JsonPropertyName("sla_patterns")]
    public List<IdsSlaPatternRowDto> SlaPatterns { get; init; } = new();

    [JsonPropertyName("area_summaries")]
    public List<IdsAreaSummaryDto> AreaSummaries { get; init; } = new();
}
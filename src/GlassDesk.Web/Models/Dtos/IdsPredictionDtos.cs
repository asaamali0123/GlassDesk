using System.Text.Json.Serialization;

namespace GlassDesk.Web.Models.Dtos;

// =========================================================
// 1. Demand Forecasting DTOs
// =========================================================

public record IdsDemandPredictionRequest
{
    [JsonPropertyName("dataset")]
    public string Dataset { get; init; } = "real";

    [JsonPropertyName("horizon_days")]
    public int HorizonDays { get; init; } = 30;

    [JsonPropertyName("department_id")]
    public string? DepartmentId { get; init; }

    [JsonPropertyName("category_id")]
    public string? CategoryId { get; init; }
}

public record IdsDailyDemandPointDto
{
    [JsonPropertyName("date_utc")]
    public string DateUtc { get; init; } = string.Empty;

    [JsonPropertyName("predicted_complaint_count")]
    public double PredictedComplaintCount { get; init; }

    [JsonPropertyName("baseline_complaint_count")]
    public double BaselineComplaintCount { get; init; }

    [JsonPropertyName("confidence_interval_p10")]
    public double? ConfidenceIntervalP10 { get; init; }

    [JsonPropertyName("confidence_interval_p90")]
    public double? ConfidenceIntervalP90 { get; init; }

    [JsonPropertyName("uncertainty_available")]
    public bool UncertaintyAvailable { get; init; }
}

public record IdsHistoricalDemandPointDto
{
    [JsonPropertyName("date_utc")]
    public string DateUtc { get; init; } = string.Empty;

    [JsonPropertyName("actual_complaint_count")]
    public double ActualComplaintCount { get; init; }
}

public record IdsDemandPredictionResponseDto
{
    [JsonPropertyName("is_advisory")]
    public bool IsAdvisory { get; init; } = true;

    [JsonPropertyName("provenance")]
    public string Provenance { get; init; } = "real";

    [JsonPropertyName("model_name")]
    public string ModelName { get; init; } = string.Empty;

    [JsonPropertyName("model_version")]
    public string ModelVersion { get; init; } = string.Empty;

    [JsonPropertyName("dataset_version")]
    public string DatasetVersion { get; init; } = string.Empty;

    [JsonPropertyName("generated_at_utc")]
    public DateTime GeneratedAtUtc { get; init; }

    [JsonPropertyName("horizon_days")]
    public int HorizonDays { get; init; }

    [JsonPropertyName("department_id")]
    public string? DepartmentId { get; init; }

    [JsonPropertyName("category_id")]
    public string? CategoryId { get; init; }

    [JsonPropertyName("total_forecasted_volume")]
    public double TotalForecastedVolume { get; init; }

    [JsonPropertyName("readiness_status")]
    public string ReadinessStatus { get; init; } = string.Empty;

    [JsonPropertyName("evaluation_wape")]
    public double? EvaluationWape { get; init; }

    [JsonPropertyName("historical_window_days")]
    public int HistoricalWindowDays { get; init; }

    [JsonPropertyName("historical_daily")]
    public List<IdsHistoricalDemandPointDto> HistoricalDaily { get; init; } = new();

    [JsonPropertyName("daily_forecasts")]
    public List<IdsDailyDemandPointDto> DailyForecasts { get; init; } = new();

    [JsonPropertyName("limitations")]
    public string Limitations { get; init; } = string.Empty;
}

// =========================================================
// 2. Complaint Delay-Risk Classification DTOs
// =========================================================

public record IdsComplaintInferenceFeaturesDto
{
    [JsonPropertyName("assigned_department_id")]
    public string AssignedDepartmentId { get; init; } = string.Empty;

    [JsonPropertyName("category_id")]
    public string CategoryId { get; init; } = string.Empty;

    [JsonPropertyName("approximate_area")]
    public string ApproximateArea { get; init; } = string.Empty;

    [JsonPropertyName("official_priority")]
    public int OfficialPriority { get; init; } = 2;

    [JsonPropertyName("citizen_urgency")]
    public int CitizenUrgency { get; init; } = 2;

    [JsonPropertyName("transfer_count")]
    public int TransferCount { get; init; }

    [JsonPropertyName("citizen_evidence_count")]
    public int CitizenEvidenceCount { get; init; }

    [JsonPropertyName("created_at_utc")]
    public DateTime CreatedAtUtc { get; init; }

    [JsonPropertyName("assigned_at_utc")]
    public DateTime? AssignedAtUtc { get; init; }

    [JsonPropertyName("acknowledged_at_utc")]
    public DateTime? AcknowledgedAtUtc { get; init; }

    [JsonPropertyName("ack_deadline_utc")]
    public DateTime? AckDeadlineUtc { get; init; }

    [JsonPropertyName("resolution_sla_deadline_utc")]
    public DateTime? ResolutionSlaDeadlineUtc { get; init; }

    [JsonPropertyName("initial_ack_delay_hours")]
    public double? InitialAckDelayHours { get; init; }

    [JsonPropertyName("prediction_time_utc")]
    public DateTime? PredictionTimeUtc { get; init; }
}

public record IdsDelayRiskPredictionRequest
{
    [JsonPropertyName("dataset")]
    public string Dataset { get; init; } = "real";

    [JsonPropertyName("complaint_features")]
    public IdsComplaintInferenceFeaturesDto ComplaintFeatures { get; init; } = new();
}

public record IdsDelayRiskPredictionResponseDto
{
    [JsonPropertyName("is_advisory")]
    public bool IsAdvisory { get; init; } = true;

    [JsonPropertyName("provenance")]
    public string Provenance { get; init; } = "real";

    [JsonPropertyName("model_name")]
    public string ModelName { get; init; } = string.Empty;

    [JsonPropertyName("model_version")]
    public string ModelVersion { get; init; } = string.Empty;

    [JsonPropertyName("dataset_version")]
    public string DatasetVersion { get; init; } = string.Empty;

    [JsonPropertyName("generated_at_utc")]
    public DateTime GeneratedAtUtc { get; init; }

    [JsonPropertyName("breach_probability")]
    public double BreachProbability { get; init; }

    [JsonPropertyName("risk_tier")]
    public string RiskTier { get; init; } = "Low";

    [JsonPropertyName("display_badge")]
    public string DisplayBadge { get; init; } = string.Empty;

    [JsonPropertyName("baseline_risk_probability")]
    public double BaselineRiskProbability { get; init; }

    [JsonPropertyName("contributing_factors")]
    public List<string> ContributingFactors { get; init; } = new();

    [JsonPropertyName("readiness_status")]
    public string ReadinessStatus { get; init; } = string.Empty;

    [JsonPropertyName("evaluation_pr_auc")]
    public double? EvaluationPrAuc { get; init; }

    [JsonPropertyName("threshold_policy")]
    public string ThresholdPolicy { get; init; } = string.Empty;

    [JsonPropertyName("limitations")]
    public string Limitations { get; init; } = string.Empty;
}

// =========================================================
// 3. Department Performance Forecasting DTOs
// =========================================================

public record IdsDepartmentPerformancePredictionRequest
{
    [JsonPropertyName("dataset")]
    public string Dataset { get; init; } = "real";

    [JsonPropertyName("department_id")]
    public string? DepartmentId { get; init; }

    [JsonPropertyName("horizon_periods")]
    public int HorizonPeriods { get; init; } = 3;
}

public record IdsPerformanceMetricForecastDto
{
    [JsonPropertyName("metric_key")]
    public string MetricKey { get; init; } = string.Empty;

    [JsonPropertyName("metric_label")]
    public string MetricLabel { get; init; } = string.Empty;

    [JsonPropertyName("historical_last_value")]
    public double? HistoricalLastValue { get; init; }

    [JsonPropertyName("forecasted_value")]
    public double? ForecastedValue { get; init; }

    [JsonPropertyName("unit")]
    public string Unit { get; init; } = string.Empty;

    [JsonPropertyName("trend_direction")]
    public string TrendDirection { get; init; } = "stable";
}

public record IdsDepartmentPerformanceComparisonDto
{
    [JsonPropertyName("department_id")]
    public string DepartmentId { get; init; } = string.Empty;

    [JsonPropertyName("department_name")]
    public string DepartmentName { get; init; } = string.Empty;

    [JsonPropertyName("department_code")]
    public string DepartmentCode { get; init; } = string.Empty;

    [JsonPropertyName("total_complaints")]
    public int TotalComplaints { get; init; }

    [JsonPropertyName("resolution_rate_forecast")]
    public double? ResolutionRateForecast { get; init; }

    [JsonPropertyName("on_time_resolution_forecast")]
    public double? OnTimeResolutionForecast { get; init; }

    [JsonPropertyName("workload_management_forecast")]
    public double? WorkloadManagementForecast { get; init; }

    [JsonPropertyName("resolution_time_forecast")]
    public double? ResolutionTimeForecast { get; init; }
}

public record IdsDepartmentPerformancePredictionResponseDto
{
    [JsonPropertyName("is_advisory")]
    public bool IsAdvisory { get; init; } = true;

    [JsonPropertyName("provenance")]
    public string Provenance { get; init; } = "real";

    [JsonPropertyName("model_name")]
    public string ModelName { get; init; } = string.Empty;

    [JsonPropertyName("model_version")]
    public string ModelVersion { get; init; } = string.Empty;

    [JsonPropertyName("dataset_version")]
    public string DatasetVersion { get; init; } = string.Empty;

    [JsonPropertyName("generated_at_utc")]
    public DateTime GeneratedAtUtc { get; init; }

    [JsonPropertyName("department_id")]
    public string? DepartmentId { get; init; }

    [JsonPropertyName("is_ml_trained")]
    public bool IsMlTrained { get; init; }

    [JsonPropertyName("model_type")]
    public string ModelType { get; init; } = string.Empty;

    [JsonPropertyName("readiness_status")]
    public string ReadinessStatus { get; init; } = string.Empty;

    [JsonPropertyName("evaluation_mase")]
    public double? EvaluationMase { get; init; }

    [JsonPropertyName("metric_forecasts")]
    public List<IdsPerformanceMetricForecastDto> MetricForecasts { get; init; } = new();

    [JsonPropertyName("department_comparisons")]
    public List<IdsDepartmentPerformanceComparisonDto> DepartmentComparisons { get; init; } = new();

    [JsonPropertyName("limitations")]
    public string Limitations { get; init; } = string.Empty;
}

// =========================================================
// 4. Hotspot Forecasting DTOs
// =========================================================

public record IdsHotspotPredictionRequest
{
    [JsonPropertyName("dataset")]
    public string Dataset { get; init; } = "real";

    [JsonPropertyName("horizon_weeks")]
    public int HorizonWeeks { get; init; } = 4;

    [JsonPropertyName("department_id")]
    public string? DepartmentId { get; init; }

    [JsonPropertyName("category_id")]
    public string? CategoryId { get; init; }

    [JsonPropertyName("top_k")]
    public int TopK { get; init; } = 3;
}

public record IdsLocalityHotspotForecastDto
{
    [JsonPropertyName("rank")]
    public int Rank { get; init; }

    [JsonPropertyName("approximate_area")]
    public string ApproximateArea { get; init; } = string.Empty;

    [JsonPropertyName("category_id")]
    public string? CategoryId { get; init; }

    [JsonPropertyName("forecasted_complaint_count")]
    public double ForecastedComplaintCount { get; init; }

    [JsonPropertyName("baseline_count")]
    public double BaselineCount { get; init; }

    [JsonPropertyName("density_tier")]
    public string DensityTier { get; init; } = "Low";

    [JsonPropertyName("is_suppressed")]
    public bool IsSuppressed { get; init; }
}

public record IdsHotspotPredictionResponseDto
{
    [JsonPropertyName("is_advisory")]
    public bool IsAdvisory { get; init; } = true;

    [JsonPropertyName("provenance")]
    public string Provenance { get; init; } = "real";

    [JsonPropertyName("model_name")]
    public string ModelName { get; init; } = string.Empty;

    [JsonPropertyName("model_version")]
    public string ModelVersion { get; init; } = string.Empty;

    [JsonPropertyName("dataset_version")]
    public string DatasetVersion { get; init; } = string.Empty;

    [JsonPropertyName("generated_at_utc")]
    public DateTime GeneratedAtUtc { get; init; }

    [JsonPropertyName("horizon_weeks")]
    public int HorizonWeeks { get; init; }

    [JsonPropertyName("department_id")]
    public string? DepartmentId { get; init; }

    [JsonPropertyName("category_id")]
    public string? CategoryId { get; init; }

    [JsonPropertyName("top_hotspots")]
    public List<IdsLocalityHotspotForecastDto> TopHotspots { get; init; } = new();

    [JsonPropertyName("suppressed_localities_count")]
    public int SuppressedLocalitiesCount { get; init; }

    [JsonPropertyName("evaluation_top_k_precision")]
    public double? EvaluationTopKPrecision { get; init; }

    [JsonPropertyName("readiness_status")]
    public string ReadinessStatus { get; init; } = string.Empty;

    [JsonPropertyName("limitations")]
    public string Limitations { get; init; } = string.Empty;
}

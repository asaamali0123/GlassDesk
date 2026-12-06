using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Models.ViewModels;

public class DuplicateSuggestionViewModel
{
    public string CandidatePublicComplaintId { get; set; } = string.Empty;
    public string CandidateTitle { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string ApproximateArea { get; set; } = string.Empty;
    public ComplaintStatus Status { get; set; }
    public int SimilarityPercentage { get; set; }
    public string SimilarityLevel { get; set; } = string.Empty;
    public string MatchReason { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
}
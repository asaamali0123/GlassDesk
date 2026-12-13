using System.ComponentModel.DataAnnotations;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Models.ViewModels;

public class DepartmentQueueViewModel
{
    public string DepartmentId { get; set; } = string.Empty;
    public string DepartmentName { get; set; } = string.Empty;
    public List<Complaint> Complaints { get; set; } = new();
    public string? CurrentFilter { get; set; }
    public string? SearchQuery { get; set; }
    public string? PriorityFilter { get; set; }

    public int AllActiveCount { get; set; }
    public int VerifiedAssignedCount { get; set; }
    public int TransferredCount { get; set; }
    public int ReopenedCount { get; set; }
    public int InProgressCount { get; set; }

    public HashSet<string> OverdueComplaintIds { get; set; } = new();
    public int OverdueCount => OverdueComplaintIds.Count;

    // DSA Component A: Custom Heap Priority Queue Peek (Next Recommended Operational Task)
    public Complaint? NextRecommendedTask { get; set; }

    public int TotalCount => AllActiveCount > 0 ? AllActiveCount : Complaints.Count;
}

public class DepartmentComplaintDetailViewModel
{
    public Complaint Complaint { get; set; } = new();
    public List<ComplaintAction> Timeline { get; set; } = new();
    public AddProgressUpdateViewModel ProgressModel { get; set; } = new();
    public SubmitResolutionViewModel ResolutionModel { get; set; } = new();
    public string? AcknowledgeNotes { get; set; }

    public List<EvidenceItemViewModel> EvidenceItems { get; set; } = new();
    public DepartmentEvidenceUploadViewModel EvidenceUploadModel { get; set; } = new();
    public bool HasValidResolutionEvidence { get; set; }

    public bool IsAckOverdue { get; set; }
    public bool IsResolutionOverdue { get; set; }
    public ComplaintDelayRiskCardViewModel? DelayRiskCard { get; set; }

    // DSA Component D: Advisory Duplicate / Recurring Suggestions
    public List<DuplicateSuggestionViewModel> DuplicateSuggestions { get; set; } = new();
}

public class AddProgressUpdateViewModel
{
    [Required(ErrorMessage = "Complaint identifier is required")]
    public string ComplaintId { get; set; } = string.Empty;

    public string PublicComplaintId { get; set; } = string.Empty;

    [Required(ErrorMessage = "Progress update message is required")]
    [StringLength(1000, MinimumLength = 5, ErrorMessage = "Progress update must be between 5 and 1000 characters")]
    [Display(Name = "Public Progress Update")]
    public string PublicSummary { get; set; } = string.Empty;

    [StringLength(2000, ErrorMessage = "Internal notes cannot exceed 2000 characters")]
    [Display(Name = "Internal Staff Notes (Optional - Staff Only)")]
    public string? InternalNotes { get; set; }
}

public class SubmitResolutionViewModel
{
    [Required(ErrorMessage = "Complaint identifier is required")]
    public string ComplaintId { get; set; } = string.Empty;

    public string PublicComplaintId { get; set; } = string.Empty;

    [Required(ErrorMessage = "A resolution summary is required")]
    [StringLength(2000, MinimumLength = 10, ErrorMessage = "Resolution summary must be between 10 and 2000 characters")]
    [Display(Name = "Official Resolution Summary")]
    public string ResolutionSummary { get; set; } = string.Empty;

    [StringLength(2000, ErrorMessage = "Internal notes cannot exceed 2000 characters")]
    [Display(Name = "Internal Staff Resolution Notes (Optional - Staff Only)")]
    public string? InternalNotes { get; set; }
}
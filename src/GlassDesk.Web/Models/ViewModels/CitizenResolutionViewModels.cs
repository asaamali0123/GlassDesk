using System.ComponentModel.DataAnnotations;

namespace GlassDesk.Web.Models.ViewModels;

public class CitizenDisputeViewModel
{
    [Required(ErrorMessage = "Complaint identifier is required")]
    public string ComplaintId { get; set; } = string.Empty;

    [Required(ErrorMessage = "A dispute reason is required")]
    [StringLength(1500, MinimumLength = 10, ErrorMessage = "Dispute reason must be between 10 and 1500 characters")]
    [Display(Name = "Reason for Disputing Resolution")]
    public string DisputeReason { get; set; } = string.Empty;
}

public class CitizenReopenRequestViewModel
{
    [Required(ErrorMessage = "Complaint identifier is required")]
    public string ComplaintId { get; set; } = string.Empty;

    [Required(ErrorMessage = "A reopening reason is required")]
    [StringLength(1500, MinimumLength = 10, ErrorMessage = "Reopening reason must be between 10 and 1500 characters")]
    [Display(Name = "Reason for Requesting Reopening")]
    public string ReopenReason { get; set; } = string.Empty;
}

public class CitizenFeedbackViewModel
{
    [Required(ErrorMessage = "Complaint identifier is required")]
    public string ComplaintId { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please select a star rating from 1 to 5")]
    [Range(1, 5, ErrorMessage = "Rating must be between 1 and 5 stars")]
    [Display(Name = "Satisfaction Rating (1 to 5 Stars)")]
    public int Rating { get; set; } = 5;

    [StringLength(1000, ErrorMessage = "Comment cannot exceed 1000 characters")]
    [Display(Name = "Optional Feedback Comment (Private)")]
    public string? Comment { get; set; }
}

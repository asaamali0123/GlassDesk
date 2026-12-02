using System.ComponentModel.DataAnnotations;
using GlassDesk.Web.Domain.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace GlassDesk.Web.Models.ViewModels;

public class SubmitComplaintViewModel
{
    [Required(ErrorMessage = "Title is required")]
    [StringLength(150, MinimumLength = 5, ErrorMessage = "Title must be between 5 and 150 characters")]
    [Display(Name = "Complaint Title")]
    public string Title { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please select a category")]
    [Display(Name = "Civic Category")]
    public string CategoryId { get; set; } = string.Empty;

    [Required(ErrorMessage = "Approximate area or locality is required")]
    [StringLength(100, MinimumLength = 3, ErrorMessage = "Area must be between 3 and 100 characters")]
    [Display(Name = "Approximate Area / Locality")]
    public string ApproximateArea { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please indicate perceived urgency")]
    [Display(Name = "Perceived Urgency")]
    public UrgencyLevel CitizenUrgency { get; set; } = UrgencyLevel.Normal;

    [Required(ErrorMessage = "Detailed description is required")]
    [StringLength(2000, MinimumLength = 15, ErrorMessage = "Description must be between 15 and 2000 characters")]
    [Display(Name = "Issue Description")]
    public string Description { get; set; } = string.Empty;

    [StringLength(300, ErrorMessage = "Evidence caption cannot exceed 300 characters")]
    [Display(Name = "Evidence Caption / Context (Optional)")]
    public string? EvidenceCaption { get; set; }

    [Display(Name = "Supporting Evidence Files (Optional)")]
    public List<IFormFile>? EvidenceFiles { get; set; }

    // Dropdown list populated from MongoDB
    public List<SelectListItem> Categories { get; set; } = new();
}
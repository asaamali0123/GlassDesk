using System.ComponentModel.DataAnnotations;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace GlassDesk.Web.Models.ViewModels;

public class ReviewComplaintViewModel
{
    public string ComplaintId { get; set; } = string.Empty;
    public string PublicComplaintId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string ApproximateArea { get; set; } = string.Empty;
    public UrgencyLevel CitizenUrgency { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    [Required(ErrorMessage = "Please select the responsible department")]
    [Display(Name = "Assigned Department")]
    public string AssignedDepartmentId { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please assign an official priority level")]
    [Display(Name = "Official Priority")]
    public PriorityLevel OfficialPriority { get; set; } = PriorityLevel.Normal;

    [Required(ErrorMessage = "A justification reason for the assigned priority is mandatory")]
    [StringLength(500, MinimumLength = 5, ErrorMessage = "Priority reason must be between 5 and 500 characters")]
    [Display(Name = "Priority Justification / Verification Reason")]
    public string PriorityReason { get; set; } = string.Empty;

    // Dropdowns for departments
    public List<SelectListItem> Departments { get; set; } = new();
}
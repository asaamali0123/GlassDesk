using System.ComponentModel.DataAnnotations;
using GlassDesk.Web.Domain.Enums;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace GlassDesk.Web.Models.ViewModels;

public class TransferComplaintViewModel
{
    [Required(ErrorMessage = "Complaint identifier is required")]
    public string ComplaintId { get; set; } = string.Empty;

    public string PublicComplaintId { get; set; } = string.Empty;
    public string ComplaintTitle { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string ApproximateArea { get; set; } = string.Empty;
    public ComplaintStatus CurrentStatus { get; set; }

    public string CurrentDepartmentId { get; set; } = string.Empty;
    public string CurrentDepartmentName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please select a valid destination department")]
    [Display(Name = "Destination Department")]
    public string DestinationDepartmentId { get; set; } = string.Empty;

    [Required(ErrorMessage = "A transfer justification reason is required")]
    [StringLength(1000, MinimumLength = 10, ErrorMessage = "Transfer justification reason must be between 10 and 1000 characters")]
    [Display(Name = "Transfer Justification Reason")]
    public string TransferReason { get; set; } = string.Empty;

    [StringLength(2000, ErrorMessage = "Internal handoff notes cannot exceed 2000 characters")]
    [Display(Name = "Internal Staff Handoff Notes (Optional - Staff Only)")]
    public string? InternalHandoffNotes { get; set; }

    public List<SelectListItem> AvailableDepartments { get; set; } = new();
}
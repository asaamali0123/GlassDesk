using System.ComponentModel.DataAnnotations;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace GlassDesk.Web.Models.ViewModels;

public class AdminStaffListItemViewModel
{
    public string Id { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    public string? DepartmentName { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public class AdminStaffIndexViewModel
{
    public List<AdminStaffListItemViewModel> StaffAccounts { get; set; } = new();
    public int ActiveAdminCount => StaffAccounts.Count(u => u.Role == UserRole.Administrator && u.IsActive);
    public int ActiveStaffCount => StaffAccounts.Count(u => u.IsActive);
}

public class CreateStaffViewModel
{
    [Required(ErrorMessage = "Full name is required")]
    [StringLength(100, MinimumLength = 3, ErrorMessage = "Full name must be between 3 and 100 characters")]
    [Display(Name = "Full Name")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Email address is required")]
    [EmailAddress(ErrorMessage = "Enter a valid email address")]
    [Display(Name = "Official Email Address")]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Password is required")]
    [StringLength(100, MinimumLength = 12, ErrorMessage = "Password must be at least 12 characters")]
    [DataType(DataType.Password)]
    [Display(Name = "Initial Password (Minimum 12 characters)")]
    public string Password { get; set; } = string.Empty;

    [Required(ErrorMessage = "Staff role is required")]
    [Display(Name = "Assigned Staff Role")]
    public UserRole Role { get; set; } = UserRole.DepartmentOfficer;

    [Display(Name = "Department (Required for Department Officers)")]
    public string? DepartmentId { get; set; }

    public List<SelectListItem> RoleOptions { get; set; } = new();
    public List<SelectListItem> DepartmentOptions { get; set; } = new();
}

public class EditStaffViewModel
{
    [Required]
    public string UserId { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;
    public bool IsActive { get; set; }

    [Required(ErrorMessage = "Full name is required")]
    [StringLength(100, MinimumLength = 3, ErrorMessage = "Full name must be between 3 and 100 characters")]
    [Display(Name = "Full Name")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Staff role is required")]
    [Display(Name = "Assigned Staff Role")]
    public UserRole Role { get; set; }

    [Display(Name = "Department (Required for Department Officers)")]
    public string? DepartmentId { get; set; }

    public List<SelectListItem> RoleOptions { get; set; } = new();
    public List<SelectListItem> DepartmentOptions { get; set; } = new();
}

public class AdminSlaSettingsViewModel
{
    public int Version { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public string? UpdatedByName { get; set; }

    [Required]
    [Range(1, 720, ErrorMessage = "Must be between 1 and 720 hours")]
    [Display(Name = "Critical — Acknowledgment (Hours)")]
    public int CriticalAckHours { get; set; }

    [Required]
    [Range(1, 2160, ErrorMessage = "Must be between 1 and 2160 hours")]
    [Display(Name = "Critical — Resolution (Hours)")]
    public int CriticalResolutionHours { get; set; }

    [Required]
    [Range(1, 720, ErrorMessage = "Must be between 1 and 720 hours")]
    [Display(Name = "High — Acknowledgment (Hours)")]
    public int HighAckHours { get; set; }

    [Required]
    [Range(1, 2160, ErrorMessage = "Must be between 1 and 2160 hours")]
    [Display(Name = "High — Resolution (Hours)")]
    public int HighResolutionHours { get; set; }

    [Required]
    [Range(1, 720, ErrorMessage = "Must be between 1 and 720 hours")]
    [Display(Name = "Normal — Acknowledgment (Hours)")]
    public int NormalAckHours { get; set; }

    [Required]
    [Range(1, 2160, ErrorMessage = "Must be between 1 and 2160 hours")]
    [Display(Name = "Normal — Resolution (Hours)")]
    public int NormalResolutionHours { get; set; }

    [Required]
    [Range(1, 720, ErrorMessage = "Must be between 1 and 720 hours")]
    [Display(Name = "Low — Acknowledgment (Hours)")]
    public int LowAckHours { get; set; }

    [Required]
    [Range(1, 2160, ErrorMessage = "Must be between 1 and 2160 hours")]
    [Display(Name = "Low — Resolution (Hours)")]
    public int LowResolutionHours { get; set; }
}

public class AdminAuditLogsViewModel
{
    public List<SystemAuditLog> Logs { get; set; } = new();
}
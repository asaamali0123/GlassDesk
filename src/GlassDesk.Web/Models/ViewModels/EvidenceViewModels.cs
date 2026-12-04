using System.ComponentModel.DataAnnotations;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using Microsoft.AspNetCore.Http;

namespace GlassDesk.Web.Models.ViewModels;

public class EvidenceItemViewModel
{
    public string Id { get; set; } = string.Empty;
    public string PublicComplaintId { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;
    public EvidenceType EvidenceType { get; set; }
    public bool IsInternal { get; set; }
    public string ContentType { get; set; } = string.Empty;
    public string FileExtension { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public UserRole UploadedByRole { get; set; }
    public string? UploadedByName { get; set; }
    public string? DepartmentName { get; set; }
    public string? Caption { get; set; }
    public DateTime UploadedAtUtc { get; set; }

    public string TypeLabel => EvidenceType switch
    {
        EvidenceType.CitizenInitial => "Citizen Initial",
        EvidenceType.CitizenFollowUp => "Citizen Follow-Up",
        EvidenceType.DepartmentOperational => "Department Operational",
        EvidenceType.ResolutionEvidence => "Resolution Evidence",
        _ => EvidenceType.ToString()
    };

    public string FormattedFileSize
    {
        get
        {
            if (FileSizeBytes < 1024)
            {
                return $"{FileSizeBytes} B";
            }
            if (FileSizeBytes < 1024 * 1024)
            {
                return $"{FileSizeBytes / 1024.0:F1} KB";
            }
            return $"{FileSizeBytes / (1024.0 * 1024.0):F2} MB";
        }
    }

    public static EvidenceItemViewModel FromEntity(EvidenceAttachment entity, bool includeStaffAttribution)
    {
        return new EvidenceItemViewModel
        {
            Id = entity.Id,
            PublicComplaintId = entity.PublicComplaintId,
            OriginalFileName = entity.OriginalFileName,
            EvidenceType = entity.EvidenceType,
            IsInternal = entity.IsInternal,
            ContentType = entity.ContentType,
            FileExtension = entity.FileExtension,
            FileSizeBytes = entity.FileSizeBytes,
            UploadedByRole = entity.UploadedByRole,
            UploadedByName = includeStaffAttribution ? entity.UploadedByName : null,
            DepartmentName = includeStaffAttribution ? entity.DepartmentName : null,
            Caption = entity.Caption,
            UploadedAtUtc = entity.UploadedAtUtc
        };
    }
}

public class CitizenEvidenceUploadViewModel
{
    [Required(ErrorMessage = "Complaint identifier is required")]
    public string ComplaintId { get; set; } = string.Empty;

    public string PublicComplaintId { get; set; } = string.Empty;

    [StringLength(300, ErrorMessage = "Caption cannot exceed 300 characters")]
    [Display(Name = "Evidence Caption / Context (Optional)")]
    public string? Caption { get; set; }

    [Required(ErrorMessage = "Please select at least one evidence file")]
    [Display(Name = "Additional Supporting Evidence")]
    public List<IFormFile> Files { get; set; } = new();
}

public class DepartmentEvidenceUploadViewModel
{
    [Required(ErrorMessage = "Complaint identifier is required")]
    public string ComplaintId { get; set; } = string.Empty;

    public string PublicComplaintId { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please select an evidence classification")]
    [Display(Name = "Evidence Classification")]
    public EvidenceType EvidenceType { get; set; } = EvidenceType.DepartmentOperational;

    [Display(Name = "Internal Staff-Only Evidence (Hidden from Citizen)")]
    public bool IsInternal { get; set; } = false;

    [StringLength(300, ErrorMessage = "Caption cannot exceed 300 characters")]
    [Display(Name = "Evidence Caption / Operational Note (Optional)")]
    public string? Caption { get; set; }

    [Required(ErrorMessage = "Please select at least one evidence file")]
    [Display(Name = "Evidence Files")]
    public List<IFormFile> Files { get; set; } = new();
}
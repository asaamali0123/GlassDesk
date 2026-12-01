using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Domain.Entities;

public class Complaint
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    // Unique random public ID (e.g., GD-20261031-7K9A)
    public string PublicComplaintId { get; set; } = string.Empty;

    public string CitizenId { get; set; } = string.Empty;
    public string CitizenFullName { get; set; } = string.Empty;
    public string CitizenEmail { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ApproximateArea { get; set; } = string.Empty;

    public string CategoryId { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;

    // Citizen input vs. official staff priority
    public UrgencyLevel CitizenUrgency { get; set; } = UrgencyLevel.Normal;
    public PriorityLevel? OfficialPriority { get; set; }
    public string? PriorityReason { get; set; }

    public ComplaintStatus Status { get; set; } = ComplaintStatus.Submitted;

    // Department routing
    public string? AssignedDepartmentId { get; set; }
    public string? AssignedDepartmentName { get; set; }

    // Transfer tracking
    public int TransferCount { get; set; } = 0;
    public string? PreviousDepartmentId { get; set; }
    public string? PreviousDepartmentName { get; set; }
    public DateTime? TransferredAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAtUtc { get; set; }
    public DateTime? AcknowledgedAtUtc { get; set; }
}
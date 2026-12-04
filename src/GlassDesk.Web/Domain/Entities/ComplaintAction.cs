using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Domain.Entities;

public class ComplaintAction
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string ComplaintId { get; set; } = string.Empty;
    public string PublicComplaintId { get; set; } = string.Empty;

    public string ActionType { get; set; } = string.Empty;
    public string ActorId { get; set; } = string.Empty;
    public string ActorName { get; set; } = string.Empty;
    public UserRole ActorRole { get; set; }

    public ComplaintStatus? FromStatus { get; set; }
    public ComplaintStatus ToStatus { get; set; }

    public string Reason { get; set; } = string.Empty;
    public string PublicSummary { get; set; } = string.Empty;
    public string? InternalNotes { get; set; }

    // Optional structured transfer metadata (null for non-transfer actions)
    public string? FromDepartmentId { get; set; }
    public string? FromDepartmentName { get; set; }
    public string? ToDepartmentId { get; set; }
    public string? ToDepartmentName { get; set; }
    public DateTime? PreviousAcknowledgedAtUtc { get; set; }

    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}
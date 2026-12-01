using GlassDesk.Web.Domain.Enums;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GlassDesk.Web.Domain.Entities;

public class Notification
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    // Specific recipient user ID, or null for department-scoped fallback alerts
    public string? RecipientUserId { get; set; }

    // Populated when targeting destination Department Officers
    public string? TargetDepartmentId { get; set; }

    public UserRole? TargetRole { get; set; }

    public string ComplaintId { get; set; } = string.Empty;
    public string PublicComplaintId { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;

    public bool IsRead { get; set; } = false;
    public List<string> ReadByUserIds { get; set; } = new();
    public DateTime? ReadAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
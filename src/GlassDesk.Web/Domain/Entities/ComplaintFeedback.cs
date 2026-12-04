using GlassDesk.Web.Domain.Enums;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GlassDesk.Web.Domain.Entities;

public class ComplaintFeedback
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string ComplaintId { get; set; } = string.Empty;
    public string PublicComplaintId { get; set; } = string.Empty;
    public string CitizenId { get; set; } = string.Empty;

    public string? AssignedDepartmentId { get; set; }
    public string? AssignedDepartmentName { get; set; }
    public ComplaintStatus OutcomeStatusAtFeedback { get; set; }

    // 1 to 5 stars; individual comments must never be displayed publicly
    public int Rating { get; set; }
    public string? Comment { get; set; }

    public DateTime SubmittedAtUtc { get; set; } = DateTime.UtcNow;
}
using GlassDesk.Web.Domain.Enums;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GlassDesk.Web.Domain.Entities;

/// <summary>
/// One case-chat thread per complaint. Staff from the verification desk or the currently
/// assigned department share this thread with the complaint's citizen.
/// </summary>
public class ChatConversation
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string ComplaintId { get; set; } = string.Empty;
    public string PublicComplaintId { get; set; } = string.Empty;

    public string CitizenId { get; set; } = string.Empty;
    public string CitizenName { get; set; } = string.Empty;
    public string CitizenEmail { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    public string CreatedByUserId { get; set; } = string.Empty;
    public UserRole CreatedByRole { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime? LastMessageAtUtc { get; set; }
    public string? LastMessagePreview { get; set; }
    public UserRole? LastMessageSenderRole { get; set; }
}

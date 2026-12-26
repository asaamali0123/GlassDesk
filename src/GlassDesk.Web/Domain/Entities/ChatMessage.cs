using GlassDesk.Web.Domain.Enums;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GlassDesk.Web.Domain.Entities;

public class ChatMessage
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string ConversationId { get; set; } = string.Empty;
    public string ComplaintId { get; set; } = string.Empty;

    public string SenderUserId { get; set; } = string.Empty;
    public string SenderName { get; set; } = string.Empty;
    public UserRole SenderRole { get; set; }

    public string Body { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    // Shared staff mailbox: either staff side reading the thread marks citizen messages read.
    public DateTime? ReadByCitizenAtUtc { get; set; }
    public DateTime? ReadByStaffAtUtc { get; set; }
}

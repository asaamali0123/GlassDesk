using GlassDesk.Web.Domain.Enums;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GlassDesk.Web.Domain.Entities;

/// <summary>
/// Metadata for an evidence file shared inside a case chat. The physical file is stored
/// outside wwwroot through IProtectedEvidenceStorage and is only served after an
/// authorization check on the parent conversation.
/// </summary>
public class ChatAttachment
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string ConversationId { get; set; } = string.Empty;
    public string MessageId { get; set; } = string.Empty;
    public string ComplaintId { get; set; } = string.Empty;

    public string OriginalFileName { get; set; } = string.Empty;

    // Server-generated storage reference; never rendered to clients.
    public string StoredFileName { get; set; } = string.Empty;
    public string RelativeStoragePath { get; set; } = string.Empty;

    public string ContentType { get; set; } = string.Empty;
    public string FileExtension { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public string Sha256Hash { get; set; } = string.Empty;

    public string UploadedByUserId { get; set; } = string.Empty;
    public string UploadedByName { get; set; } = string.Empty;
    public UserRole UploadedByRole { get; set; }

    public DateTime UploadedAtUtc { get; set; } = DateTime.UtcNow;
}

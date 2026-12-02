using GlassDesk.Web.Domain.Enums;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GlassDesk.Web.Domain.Entities;

public class EvidenceAttachment
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string ComplaintId { get; set; } = string.Empty;
    public string PublicComplaintId { get; set; } = string.Empty;

    public EvidenceType EvidenceType { get; set; } = EvidenceType.CitizenFollowUp;
    public bool IsInternal { get; set; } = false;

    // Sanitized original filename for display only
    public string OriginalFileName { get; set; } = string.Empty;

    // Server-generated safe disk filename and relative storage reference (never exposed to clients)
    public string StoredFileName { get; set; } = string.Empty;
    public string RelativeStoragePath { get; set; } = string.Empty;

    // Verified content metadata
    public string ContentType { get; set; } = string.Empty;
    public string FileExtension { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public string Sha256Hash { get; set; } = string.Empty;

    // Uploader & audit attribution
    public string UploadedByUserId { get; set; } = string.Empty;
    public string UploadedByName { get; set; } = string.Empty;
    public UserRole UploadedByRole { get; set; }
    public string? DepartmentId { get; set; }
    public string? DepartmentName { get; set; }
    public string? Caption { get; set; }

    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAtUtc { get; set; }
    public string? DeletedByUserId { get; set; }

    public DateTime UploadedAtUtc { get; set; } = DateTime.UtcNow;
}
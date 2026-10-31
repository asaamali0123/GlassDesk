using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Domain.Entities;

public class User
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;
    public string NormalizedEmail { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;

    public UserRole Role { get; set; } = UserRole.Citizen;

    // Optional: Only populated for Department Officers
    public string? DepartmentId { get; set; }
    public string? DepartmentName { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GlassDesk.Web.Domain.Entities;

public class Category
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
    public string DefaultDepartmentId { get; set; } = string.Empty;
    public string DefaultDepartmentName { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}

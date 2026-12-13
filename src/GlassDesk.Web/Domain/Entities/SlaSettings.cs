using GlassDesk.Web.Domain.Enums;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace GlassDesk.Web.Domain.Entities;

public class SlaSettings
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string PolicyKey { get; set; } = "default";
    public int Version { get; set; } = 1;

    // Agreed defaults:
    // Critical: 2h / 24h | High: 4h / 48h | Normal: 8h / 5d (120h) | Low: 24h / 10d (240h)
    public int CriticalAckHours { get; set; } = 2;
    public int CriticalResolutionHours { get; set; } = 24;

    public int HighAckHours { get; set; } = 4;
    public int HighResolutionHours { get; set; } = 48;

    public int NormalAckHours { get; set; } = 8;
    public int NormalResolutionHours { get; set; } = 120;

    public int LowAckHours { get; set; } = 24;
    public int LowResolutionHours { get; set; } = 240;

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public string? UpdatedByUserId { get; set; }
    public string? UpdatedByName { get; set; }

    public (int AckHours, int ResolutionHours) GetTargetsForPriority(PriorityLevel priority) => priority switch
    {
        PriorityLevel.Critical => (CriticalAckHours, CriticalResolutionHours),
        PriorityLevel.High => (HighAckHours, HighResolutionHours),
        PriorityLevel.Normal => (NormalAckHours, NormalResolutionHours),
        PriorityLevel.Low => (LowAckHours, LowResolutionHours),
        _ => (NormalAckHours, NormalResolutionHours)
    };
}
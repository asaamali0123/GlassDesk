using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Services.Interfaces;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Services.Implementations;

public class SystemAuditService : ISystemAuditService
{
    private readonly GlassDeskDbContext _context;
    private readonly TimeProvider _timeProvider;

    public SystemAuditService(GlassDeskDbContext context, TimeProvider? timeProvider = null)
    {
        _context = context;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task LogAsync(
        string eventType,
        ClaimsPrincipal actor,
        string targetEntityType,
        string targetEntityId,
        string targetDisplay,
        string summary,
        string? details = null)
    {
        var actorId = actor.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var actorName = actor.Identity?.Name ?? "Administrator";
        var roleStr = actor.FindFirstValue(ClaimTypes.Role);
        _ = Enum.TryParse<UserRole>(roleStr, out var actorRole);

        var entry = new SystemAuditLog
        {
            Id = ObjectId.GenerateNewId().ToString(),
            EventType = eventType,
            ActorId = actorId,
            ActorName = actorName,
            ActorRole = actorRole,
            TargetEntityType = targetEntityType,
            TargetEntityId = targetEntityId,
            TargetDisplay = targetDisplay,
            Summary = summary,
            Details = details,
            TimestampUtc = _timeProvider.GetUtcNow().UtcDateTime
        };

        await _context.SystemAuditLogs.InsertOneAsync(entry);
    }

    public async Task<List<SystemAuditLog>> GetRecentLogsAsync(int limit = 100)
    {
        return await _context.SystemAuditLogs
            .Find(_ => true)
            .SortByDescending(a => a.TimestampUtc)
            .Limit(limit)
            .ToListAsync();
    }
}
using System.Security.Claims;
using GlassDesk.Web.Domain.Entities;

namespace GlassDesk.Web.Services.Interfaces;

public interface ISystemAuditService
{
    Task LogAsync(
        string eventType,
        ClaimsPrincipal actor,
        string targetEntityType,
        string targetEntityId,
        string targetDisplay,
        string summary,
        string? details = null);

    Task<List<SystemAuditLog>> GetRecentLogsAsync(int limit = 100);
}
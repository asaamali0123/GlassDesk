using System.Security.Claims;
using GlassDesk.Web.Domain.Entities;

namespace GlassDesk.Web.Services.Interfaces;

public interface INotificationService
{
    Task CreateTransferNotificationsAsync(
        Complaint complaint,
        string fromDepartmentName,
        string toDepartmentId,
        string toDepartmentName);

    Task CreateResolutionSubmittedNotificationAsync(Complaint complaint);
    Task CreateResolutionAcceptedNotificationAsync(Complaint complaint);
    Task CreateDisputeNotificationsAsync(Complaint complaint);
    Task CreateDisputeDecisionNotificationsAsync(Complaint complaint, bool approved);
    Task CreateNoResponseClosureNotificationsAsync(Complaint complaint);
    Task CreateReopeningRequestedNotificationsAsync(Complaint complaint);
    Task CreateReopeningDecisionNotificationsAsync(Complaint complaint, bool approved);

    /// <summary>
    /// Creates idempotent SLA overdue escalation alerts for Supervisors and assigned Department Officers.
    /// </summary>
    Task CreateSlaOverdueNotificationsAsync(
        Complaint complaint,
        string slaType,
        DateTime deadlineUtc,
        string eventKeyPrefix);

    Task<List<Notification>> GetUserNotificationsAsync(ClaimsPrincipal user, int limit = 50);
    Task<int> GetUnreadCountAsync(ClaimsPrincipal user);
    Task<bool> MarkAsReadAsync(string notificationId, ClaimsPrincipal user);
    Task<int> MarkAllAsReadAsync(ClaimsPrincipal user);
}
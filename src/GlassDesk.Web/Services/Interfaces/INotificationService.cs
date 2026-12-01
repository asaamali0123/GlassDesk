using System.Security.Claims;
using GlassDesk.Web.Domain.Entities;

namespace GlassDesk.Web.Services.Interfaces;

public interface INotificationService
{
    /// <summary>
    /// Creates persistent in-app notifications for destination Department Officers
    /// and the owning Citizen when a complaint is transferred.
    /// Does not notify Supervisors or include private internal notes.
    /// </summary>
    Task CreateTransferNotificationsAsync(
        Complaint complaint,
        string fromDepartmentName,
        string toDepartmentId,
        string toDepartmentName);

    /// <summary>
    /// Retrieves recent notifications targeted at the authenticated user.
    /// </summary>
    Task<List<Notification>> GetUserNotificationsAsync(ClaimsPrincipal user, int limit = 50);

    /// <summary>
    /// Counts unread notifications for the authenticated user.
    /// </summary>
    Task<int> GetUnreadCountAsync(ClaimsPrincipal user);

    /// <summary>
    /// Marks a specific notification as read if owned by or targeted at the authenticated user.
    /// </summary>
    Task<bool> MarkAsReadAsync(string notificationId, ClaimsPrincipal user);

    /// <summary>
    /// Marks all unread notifications for the authenticated user as read.
    /// </summary>
    Task<int> MarkAllAsReadAsync(ClaimsPrincipal user);
}
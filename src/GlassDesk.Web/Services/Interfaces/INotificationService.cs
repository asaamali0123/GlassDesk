using System.Security.Claims;
using GlassDesk.Web.Domain.Entities;

namespace GlassDesk.Web.Services.Interfaces;

public interface INotificationService
{
    /// <summary>
    /// Creates persistent in-app notifications for destination Department Officers
    /// and the owning Citizen when a complaint is transferred. Never notifies Supervisors.
    /// </summary>
    Task CreateTransferNotificationsAsync(
        Complaint complaint,
        string fromDepartmentName,
        string toDepartmentId,
        string toDepartmentName);

    /// <summary>
    /// Notifies the owning Citizen that a resolution was submitted and the 7-day review period started.
    /// </summary>
    Task CreateResolutionSubmittedNotificationAsync(Complaint complaint);

    /// <summary>
    /// Notifies assigned Department Officers that the Citizen accepted the resolution.
    /// </summary>
    Task CreateResolutionAcceptedNotificationAsync(Complaint complaint);

    /// <summary>
    /// Notifies Supervisors (dispute review required) and assigned Department Officers that a resolution was disputed.
    /// </summary>
    Task CreateDisputeNotificationsAsync(Complaint complaint);

    /// <summary>
    /// Notifies the owning Citizen and assigned Department Officers of the Supervisor's dispute decision.
    /// </summary>
    Task CreateDisputeDecisionNotificationsAsync(Complaint complaint, bool approved);

    /// <summary>
    /// Notifies the owning Citizen and assigned Department Officers of automatic closure after 7 days with no response.
    /// </summary>
    Task CreateNoResponseClosureNotificationsAsync(Complaint complaint);

    /// <summary>
    /// Notifies Supervisors that a Citizen requested reopening of a closed complaint.
    /// </summary>
    Task CreateReopeningRequestedNotificationsAsync(Complaint complaint);

    /// <summary>
    /// Notifies the owning Citizen (and assigned Department Officers if approved) of the Supervisor's reopening decision.
    /// </summary>
    Task CreateReopeningDecisionNotificationsAsync(Complaint complaint, bool approved);

    Task<List<Notification>> GetUserNotificationsAsync(ClaimsPrincipal user, int limit = 50);
    Task<int> GetUnreadCountAsync(ClaimsPrincipal user);
    Task<bool> MarkAsReadAsync(string notificationId, ClaimsPrincipal user);
    Task<int> MarkAllAsReadAsync(ClaimsPrincipal user);
}
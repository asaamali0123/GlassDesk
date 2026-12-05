using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Services.Interfaces;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Services.Implementations;

public class NotificationService : INotificationService
{
    private readonly GlassDeskDbContext _context;
    private readonly ILogger<NotificationService> _logger;

    public NotificationService(GlassDeskDbContext context, ILogger<NotificationService> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task CreateTransferNotificationsAsync(
        Complaint complaint,
        string fromDepartmentName,
        string toDepartmentId,
        string toDepartmentName)
    {
        var now = DateTime.UtcNow;
        var eventBase = $"transfer:{complaint.Id}:{complaint.TransferCount}:{(complaint.TransferredAtUtc ?? now).Ticks}";
        var batch = new List<Notification>();

        await AppendDepartmentOfficerNotificationsAsync(
            batch,
            complaint,
            toDepartmentId,
            "ComplaintTransferred",
            $"{eventBase}:dept:{toDepartmentId}",
            $"Transferred Complaint Assigned: {complaint.PublicComplaintId}",
            $"Complaint {complaint.PublicComplaintId} ('{complaint.Title}') was transferred from {fromDepartmentName} to {toDepartmentName} and awaits department acknowledgment.",
            now);

        AppendCitizenNotification(
            batch,
            complaint,
            "ComplaintTransferred",
            $"{eventBase}:citizen",
            $"Complaint Rerouted: {complaint.PublicComplaintId}",
            $"Your complaint {complaint.PublicComplaintId} has been transferred from {fromDepartmentName} to {toDepartmentName} for further handling.",
            now);

        await InsertIdempotentlyAsync(batch, complaint.PublicComplaintId);
    }

    public async Task CreateResolutionSubmittedNotificationAsync(Complaint complaint)
    {
        var now = DateTime.UtcNow;
        var stamp = (complaint.ResolutionSubmittedAtUtc ?? now).Ticks;
        var deadlineText = complaint.ReviewDeadlineUtc?.ToLocalTime().ToString("MMM dd, yyyy HH:mm") ?? "7 days";

        var batch = new List<Notification>();
        AppendCitizenNotification(
            batch,
            complaint,
            "ResolutionSubmitted",
            $"res_submitted:{complaint.Id}:{stamp}:citizen",
            $"Resolution Submitted — 7-Day Review Started: {complaint.PublicComplaintId}",
            $"A resolution has been submitted for complaint {complaint.PublicComplaintId}. Please review and accept or dispute by {deadlineText}.",
            now);

        await InsertIdempotentlyAsync(batch, complaint.PublicComplaintId);
    }

    public async Task CreateResolutionAcceptedNotificationAsync(Complaint complaint)
    {
        if (string.IsNullOrWhiteSpace(complaint.AssignedDepartmentId))
        {
            return;
        }

        var now = DateTime.UtcNow;
        var stamp = (complaint.ClosedAtUtc ?? now).Ticks;
        var batch = new List<Notification>();

        await AppendDepartmentOfficerNotificationsAsync(
            batch,
            complaint,
            complaint.AssignedDepartmentId,
            "ResolutionAccepted",
            $"res_accepted:{complaint.Id}:{stamp}:dept:{complaint.AssignedDepartmentId}",
            $"Resolution Accepted by Citizen: {complaint.PublicComplaintId}",
            $"The citizen accepted the resolution for complaint {complaint.PublicComplaintId} ('{complaint.Title}'). Complaint is now closed.",
            now);

        await InsertIdempotentlyAsync(batch, complaint.PublicComplaintId);
    }

    public async Task CreateDisputeNotificationsAsync(Complaint complaint)
    {
        var now = DateTime.UtcNow;
        var stamp = (complaint.DisputedAtUtc ?? now).Ticks;
        var batch = new List<Notification>();

        await AppendSupervisorNotificationsAsync(
            batch,
            complaint,
            "DisputeReviewRequired",
            $"dispute_req:{complaint.Id}:{stamp}:supervisor",
            $"Dispute Review Required: {complaint.PublicComplaintId}",
            $"Citizen disputed the resolution for complaint {complaint.PublicComplaintId} ('{complaint.Title}'). Supervisory review is required.",
            now);

        if (!string.IsNullOrWhiteSpace(complaint.AssignedDepartmentId))
        {
            await AppendDepartmentOfficerNotificationsAsync(
                batch,
                complaint,
                complaint.AssignedDepartmentId,
                "ResolutionDisputed",
                $"dispute_req:{complaint.Id}:{stamp}:dept:{complaint.AssignedDepartmentId}",
                $"Resolution Disputed by Citizen: {complaint.PublicComplaintId}",
                $"The resolution for complaint {complaint.PublicComplaintId} was disputed by the citizen and is under Supervisor review.",
                now);
        }

        await InsertIdempotentlyAsync(batch, complaint.PublicComplaintId);
    }

    public async Task CreateDisputeDecisionNotificationsAsync(Complaint complaint, bool approved)
    {
        var now = DateTime.UtcNow;
        var stamp = (complaint.SupervisorDecisionAtUtc ?? now).Ticks;
        var batch = new List<Notification>();

        var citizenMsg = approved
            ? $"Your dispute for complaint {complaint.PublicComplaintId} was approved. The complaint has been reopened for department rework."
            : $"Your dispute for complaint {complaint.PublicComplaintId} was reviewed and the department's resolution was upheld.";

        AppendCitizenNotification(
            batch,
            complaint,
            "DisputeDecisionCompleted",
            $"dispute_dec:{complaint.Id}:{stamp}:citizen",
            $"Dispute Decision Completed: {complaint.PublicComplaintId}",
            citizenMsg,
            now);

        if (!string.IsNullOrWhiteSpace(complaint.AssignedDepartmentId))
        {
            var deptMsg = approved
                ? $"Supervisor upheld the citizen dispute for {complaint.PublicComplaintId}. The complaint is now Reopened and requires acknowledgment and fresh resolution evidence."
                : $"Supervisor upheld your department's resolution for disputed complaint {complaint.PublicComplaintId}.";

            await AppendDepartmentOfficerNotificationsAsync(
                batch,
                complaint,
                complaint.AssignedDepartmentId,
                "DisputeDecisionCompleted",
                $"dispute_dec:{complaint.Id}:{stamp}:dept:{complaint.AssignedDepartmentId}",
                $"Supervisor Dispute Decision: {complaint.PublicComplaintId}",
                deptMsg,
                now);
        }

        await InsertIdempotentlyAsync(batch, complaint.PublicComplaintId);
    }

    public async Task CreateNoResponseClosureNotificationsAsync(Complaint complaint)
    {
        var now = DateTime.UtcNow;
        var stamp = (complaint.ResolutionSubmittedAtUtc ?? complaint.ClosedAtUtc ?? now).Ticks;
        var batch = new List<Notification>();

        AppendCitizenNotification(
            batch,
            complaint,
            "ClosedNoResponse",
            $"no_resp_close:{complaint.Id}:{stamp}:citizen",
            $"Complaint Closed (No Citizen Response): {complaint.PublicComplaintId}",
            $"The 7-day citizen review period for complaint {complaint.PublicComplaintId} ended without a response, so the complaint has been closed. You may request reopening or submit optional feedback.",
            now);

        if (!string.IsNullOrWhiteSpace(complaint.AssignedDepartmentId))
        {
            await AppendDepartmentOfficerNotificationsAsync(
                batch,
                complaint,
                complaint.AssignedDepartmentId,
                "ClosedNoResponse",
                $"no_resp_close:{complaint.Id}:{stamp}:dept:{complaint.AssignedDepartmentId}",
                $"Auto-Closed (No Citizen Response): {complaint.PublicComplaintId}",
                $"Complaint {complaint.PublicComplaintId} closed automatically after the 7-day citizen review deadline elapsed.",
                now);
        }

        await InsertIdempotentlyAsync(batch, complaint.PublicComplaintId);
    }

    public async Task CreateReopeningRequestedNotificationsAsync(Complaint complaint)
    {
        var now = DateTime.UtcNow;
        var stamp = (complaint.ReopenRequestedAtUtc ?? now).Ticks;
        var batch = new List<Notification>();

        await AppendSupervisorNotificationsAsync(
            batch,
            complaint,
            "ReopeningRequested",
            $"reopen_req:{complaint.Id}:{stamp}:supervisor",
            $"Reopening Request Submitted: {complaint.PublicComplaintId}",
            $"Citizen requested reopening of closed complaint {complaint.PublicComplaintId} ('{complaint.Title}'). Supervisory review is required.",
            now);

        await InsertIdempotentlyAsync(batch, complaint.PublicComplaintId);
    }

    public async Task CreateReopeningDecisionNotificationsAsync(Complaint complaint, bool approved)
    {
        var now = DateTime.UtcNow;
        var stamp = (complaint.SupervisorDecisionAtUtc ?? now).Ticks;
        var batch = new List<Notification>();

        var citizenMsg = approved
            ? $"Your reopening request for complaint {complaint.PublicComplaintId} was approved. The assigned department will acknowledge and resume work."
            : $"Your reopening request for complaint {complaint.PublicComplaintId} was reviewed and declined by the Supervisor.";

        AppendCitizenNotification(
            batch,
            complaint,
            "ReopeningDecisionCompleted",
            $"reopen_dec:{complaint.Id}:{stamp}:citizen",
            $"Reopening Decision Completed: {complaint.PublicComplaintId}",
            citizenMsg,
            now);

        if (approved && !string.IsNullOrWhiteSpace(complaint.AssignedDepartmentId))
        {
            await AppendDepartmentOfficerNotificationsAsync(
                batch,
                complaint,
                complaint.AssignedDepartmentId,
                "ComplaintReopened",
                $"reopen_dec:{complaint.Id}:{stamp}:dept:{complaint.AssignedDepartmentId}",
                $"Reopened Complaint Requires Acknowledgment: {complaint.PublicComplaintId}",
                $"Supervisor approved reopening for complaint {complaint.PublicComplaintId}. Please acknowledge receipt to resume work and attach fresh resolution evidence.",
                now);
        }

        await InsertIdempotentlyAsync(batch, complaint.PublicComplaintId);
    }

    public async Task CreateSlaOverdueNotificationsAsync(
        Complaint complaint,
        string slaType,
        DateTime deadlineUtc,
        string eventKeyPrefix)
    {
        var now = DateTime.UtcNow;
        var batch = new List<Notification>();
        var deptName = complaint.AssignedDepartmentName ?? "Assigned Department";
        var priorityLabel = complaint.OfficialPriority?.ToString() ?? "Normal";

        await AppendSupervisorNotificationsAsync(
            batch,
            complaint,
            $"SlaOverdue{slaType}",
            $"{eventKeyPrefix}:supervisor",
            $"SLA Escalation ({slaType} Overdue): {complaint.PublicComplaintId}",
            $"{slaType} SLA deadline ({deadlineUtc:yyyy-MM-dd HH:mm} UTC) breached for {priorityLabel}-priority complaint {complaint.PublicComplaintId} assigned to {deptName}.",
            now);

        if (!string.IsNullOrWhiteSpace(complaint.AssignedDepartmentId))
        {
            await AppendDepartmentOfficerNotificationsAsync(
                batch,
                complaint,
                complaint.AssignedDepartmentId,
                $"SlaOverdue{slaType}",
                $"{eventKeyPrefix}:dept:{complaint.AssignedDepartmentId}",
                $"Overdue {slaType} SLA Alert: {complaint.PublicComplaintId}",
                $"{slaType} SLA deadline ({deadlineUtc:yyyy-MM-dd HH:mm} UTC) has passed for {priorityLabel}-priority complaint {complaint.PublicComplaintId}. Immediate attention required.",
                now);
        }

        await InsertIdempotentlyAsync(batch, complaint.PublicComplaintId);
    }

    public async Task<List<Notification>> GetUserNotificationsAsync(ClaimsPrincipal user, int limit = 50)
    {
        var filter = BuildUserAudienceFilter(user);
        if (filter == null)
        {
            return new List<Notification>();
        }

        return await _context.Notifications
            .Find(filter)
            .SortByDescending(n => n.CreatedAtUtc)
            .Limit(limit)
            .ToListAsync();
    }

    public async Task<int> GetUnreadCountAsync(ClaimsPrincipal user)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        var audienceFilter = BuildUserAudienceFilter(user);
        if (audienceFilter == null || string.IsNullOrEmpty(userId))
        {
            return 0;
        }

        var unreadFilter = Builders<Notification>.Filter.And(
            audienceFilter,
            Builders<Notification>.Filter.Eq(n => n.IsRead, false),
            Builders<Notification>.Filter.Not(Builders<Notification>.Filter.AnyEq(n => n.ReadByUserIds, userId))
        );

        var count = await _context.Notifications.CountDocumentsAsync(unreadFilter);
        return (int)count;
    }

    public async Task<bool> MarkAsReadAsync(string notificationId, ClaimsPrincipal user)
    {
        if (!ObjectId.TryParse(notificationId, out _))
        {
            return false;
        }

        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        var audienceFilter = BuildUserAudienceFilter(user);
        if (audienceFilter == null || string.IsNullOrEmpty(userId))
        {
            return false;
        }

        var notification = await _context.Notifications
            .Find(Builders<Notification>.Filter.And(
                Builders<Notification>.Filter.Eq(n => n.Id, notificationId),
                audienceFilter))
            .FirstOrDefaultAsync();

        if (notification == null)
        {
            return false;
        }

        var now = DateTime.UtcNow;

        if (!string.IsNullOrEmpty(notification.RecipientUserId))
        {
            var update = Builders<Notification>.Update
                .Set(n => n.IsRead, true)
                .Set(n => n.ReadAtUtc, now)
                .AddToSet(n => n.ReadByUserIds, userId);

            var result = await _context.Notifications.UpdateOneAsync(
                n => n.Id == notificationId && n.RecipientUserId == userId,
                update);

            return result.ModifiedCount > 0 || notification.IsRead;
        }
        else
        {
            var update = Builders<Notification>.Update
                .AddToSet(n => n.ReadByUserIds, userId);

            var result = await _context.Notifications.UpdateOneAsync(
                n => n.Id == notificationId && n.RecipientUserId == null,
                update);

            return result.ModifiedCount > 0 || notification.ReadByUserIds.Contains(userId);
        }
    }

    public async Task<int> MarkAllAsReadAsync(ClaimsPrincipal user)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        var deptId = user.FindFirstValue("DepartmentId");

        if (string.IsNullOrEmpty(userId))
        {
            return 0;
        }

        var now = DateTime.UtcNow;
        var updatedCount = 0;

        var personalFilter = Builders<Notification>.Filter.And(
            Builders<Notification>.Filter.Eq(n => n.RecipientUserId, userId),
            Builders<Notification>.Filter.Eq(n => n.IsRead, false)
        );
        var personalUpdate = Builders<Notification>.Update
            .Set(n => n.IsRead, true)
            .Set(n => n.ReadAtUtc, now)
            .AddToSet(n => n.ReadByUserIds, userId);

        var personalResult = await _context.Notifications.UpdateManyAsync(personalFilter, personalUpdate);
        updatedCount += (int)personalResult.ModifiedCount;

        if (user.IsInRole(UserRole.DepartmentOfficer.ToString()) && !string.IsNullOrEmpty(deptId))
        {
            var deptFallbackFilter = Builders<Notification>.Filter.And(
                Builders<Notification>.Filter.Eq(n => n.RecipientUserId, null),
                Builders<Notification>.Filter.Eq(n => n.TargetDepartmentId, deptId),
                Builders<Notification>.Filter.Not(Builders<Notification>.Filter.AnyEq(n => n.ReadByUserIds, userId))
            );
            var deptFallbackUpdate = Builders<Notification>.Update
                .AddToSet(n => n.ReadByUserIds, userId);

            var deptResult = await _context.Notifications.UpdateManyAsync(deptFallbackFilter, deptFallbackUpdate);
            updatedCount += (int)deptResult.ModifiedCount;
        }

        if (user.IsInRole(UserRole.Supervisor.ToString()))
        {
            var supFallbackFilter = Builders<Notification>.Filter.And(
                Builders<Notification>.Filter.Eq(n => n.RecipientUserId, null),
                Builders<Notification>.Filter.Eq(n => n.TargetRole, UserRole.Supervisor),
                Builders<Notification>.Filter.Not(Builders<Notification>.Filter.AnyEq(n => n.ReadByUserIds, userId))
            );
            var supFallbackUpdate = Builders<Notification>.Update
                .AddToSet(n => n.ReadByUserIds, userId);

            var supResult = await _context.Notifications.UpdateManyAsync(supFallbackFilter, supFallbackUpdate);
            updatedCount += (int)supResult.ModifiedCount;
        }

        return updatedCount;
    }

    private async Task AppendDepartmentOfficerNotificationsAsync(
        List<Notification> batch,
        Complaint complaint,
        string departmentId,
        string notificationType,
        string eventKeyPrefix,
        string title,
        string message,
        DateTime now)
    {
        var targetOfficers = await _context.Users
            .Find(u => u.IsActive
                       && u.Role == UserRole.DepartmentOfficer
                       && u.DepartmentId == departmentId)
            .ToListAsync();

        if (targetOfficers.Count > 0)
        {
            foreach (var officer in targetOfficers)
            {
                batch.Add(new Notification
                {
                    Id = ObjectId.GenerateNewId().ToString(),
                    RecipientUserId = officer.Id,
                    TargetDepartmentId = departmentId,
                    TargetRole = UserRole.DepartmentOfficer,
                    ComplaintId = complaint.Id,
                    PublicComplaintId = complaint.PublicComplaintId,
                    NotificationType = notificationType,
                    EventKey = $"{eventKeyPrefix}:u:{officer.Id}",
                    Title = title,
                    Message = message,
                    IsRead = false,
                    CreatedAtUtc = now
                });
            }
        }
        else
        {
            batch.Add(new Notification
            {
                Id = ObjectId.GenerateNewId().ToString(),
                RecipientUserId = null,
                TargetDepartmentId = departmentId,
                TargetRole = UserRole.DepartmentOfficer,
                ComplaintId = complaint.Id,
                PublicComplaintId = complaint.PublicComplaintId,
                NotificationType = notificationType,
                EventKey = $"{eventKeyPrefix}:fallback",
                Title = title,
                Message = message,
                IsRead = false,
                CreatedAtUtc = now
            });
        }
    }

    private async Task AppendSupervisorNotificationsAsync(
        List<Notification> batch,
        Complaint complaint,
        string notificationType,
        string eventKeyPrefix,
        string title,
        string message,
        DateTime now)
    {
        var supervisors = await _context.Users
            .Find(u => u.IsActive && u.Role == UserRole.Supervisor)
            .ToListAsync();

        if (supervisors.Count > 0)
        {
            foreach (var supervisor in supervisors)
            {
                batch.Add(new Notification
                {
                    Id = ObjectId.GenerateNewId().ToString(),
                    RecipientUserId = supervisor.Id,
                    TargetDepartmentId = null,
                    TargetRole = UserRole.Supervisor,
                    ComplaintId = complaint.Id,
                    PublicComplaintId = complaint.PublicComplaintId,
                    NotificationType = notificationType,
                    EventKey = $"{eventKeyPrefix}:u:{supervisor.Id}",
                    Title = title,
                    Message = message,
                    IsRead = false,
                    CreatedAtUtc = now
                });
            }
        }
        else
        {
            batch.Add(new Notification
            {
                Id = ObjectId.GenerateNewId().ToString(),
                RecipientUserId = null,
                TargetDepartmentId = null,
                TargetRole = UserRole.Supervisor,
                ComplaintId = complaint.Id,
                PublicComplaintId = complaint.PublicComplaintId,
                NotificationType = notificationType,
                EventKey = $"{eventKeyPrefix}:fallback",
                Title = title,
                Message = message,
                IsRead = false,
                CreatedAtUtc = now
            });
        }
    }

    private static void AppendCitizenNotification(
        List<Notification> batch,
        Complaint complaint,
        string notificationType,
        string eventKey,
        string title,
        string message,
        DateTime now)
    {
        if (string.IsNullOrWhiteSpace(complaint.CitizenId))
        {
            return;
        }

        batch.Add(new Notification
        {
            Id = ObjectId.GenerateNewId().ToString(),
            RecipientUserId = complaint.CitizenId,
            TargetDepartmentId = null,
            TargetRole = UserRole.Citizen,
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            NotificationType = notificationType,
            EventKey = eventKey,
            Title = title,
            Message = message,
            IsRead = false,
            CreatedAtUtc = now
        });
    }

    private async Task InsertIdempotentlyAsync(List<Notification> notifications, string publicComplaintId)
    {
        if (notifications.Count == 0)
        {
            return;
        }

        var inserted = 0;
        foreach (var notif in notifications)
        {
            if (!string.IsNullOrEmpty(notif.EventKey))
            {
                var exists = await _context.Notifications
                    .Find(n => n.EventKey == notif.EventKey)
                    .AnyAsync();
                if (exists)
                {
                    continue;
                }
            }

            try
            {
                await _context.Notifications.InsertOneAsync(notif);
                inserted++;
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                _logger.LogDebug("Duplicate notification suppressed for EventKey {EventKey}.", notif.EventKey);
            }
        }

        if (inserted > 0)
        {
            _logger.LogInformation("Created {Count} in-app notifications for complaint {PublicId}.", inserted, publicComplaintId);
        }
    }

    private static FilterDefinition<Notification>? BuildUserAudienceFilter(ClaimsPrincipal user)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return null;
        }

        var personalFilter = Builders<Notification>.Filter.Eq(n => n.RecipientUserId, userId);

        if (user.IsInRole(UserRole.DepartmentOfficer.ToString()))
        {
            var deptId = user.FindFirstValue("DepartmentId");
            if (!string.IsNullOrEmpty(deptId))
            {
                var deptFallbackFilter = Builders<Notification>.Filter.And(
                    Builders<Notification>.Filter.Eq(n => n.RecipientUserId, null),
                    Builders<Notification>.Filter.Eq(n => n.TargetDepartmentId, deptId)
                );

                return Builders<Notification>.Filter.Or(personalFilter, deptFallbackFilter);
            }
        }

        if (user.IsInRole(UserRole.Supervisor.ToString()))
        {
            var supervisorFallbackFilter = Builders<Notification>.Filter.And(
                Builders<Notification>.Filter.Eq(n => n.RecipientUserId, null),
                Builders<Notification>.Filter.Eq(n => n.TargetRole, UserRole.Supervisor)
            );

            return Builders<Notification>.Filter.Or(personalFilter, supervisorFallbackFilter);
        }

        return personalFilter;
    }
}
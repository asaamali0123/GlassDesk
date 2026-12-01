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
        var notificationsToInsert = new List<Notification>();

        // 1. Target active Department Officers in the destination department
        var targetOfficers = await _context.Users
            .Find(u => u.IsActive
                       && u.Role == UserRole.DepartmentOfficer
                       && u.DepartmentId == toDepartmentId)
            .ToListAsync();

        var officerTitle = $"Transferred Complaint Assigned: {complaint.PublicComplaintId}";
        var officerMessage =
            $"Complaint {complaint.PublicComplaintId} ('{complaint.Title}') was transferred from {fromDepartmentName} to {toDepartmentName} and awaits department acknowledgment.";

        if (targetOfficers.Count > 0)
        {
            foreach (var officer in targetOfficers)
            {
                notificationsToInsert.Add(new Notification
                {
                    Id = ObjectId.GenerateNewId().ToString(),
                    RecipientUserId = officer.Id,
                    TargetDepartmentId = toDepartmentId,
                    TargetRole = UserRole.DepartmentOfficer,
                    ComplaintId = complaint.Id,
                    PublicComplaintId = complaint.PublicComplaintId,
                    Title = officerTitle,
                    Message = officerMessage,
                    IsRead = false,
                    CreatedAtUtc = now
                });
            }
        }
        else
        {
            // Fallback department-scoped alert when no active officer accounts are seeded yet
            notificationsToInsert.Add(new Notification
            {
                Id = ObjectId.GenerateNewId().ToString(),
                RecipientUserId = null,
                TargetDepartmentId = toDepartmentId,
                TargetRole = UserRole.DepartmentOfficer,
                ComplaintId = complaint.Id,
                PublicComplaintId = complaint.PublicComplaintId,
                Title = officerTitle,
                Message = officerMessage,
                IsRead = false,
                CreatedAtUtc = now
            });
        }

        // 2. Target owning Citizen (public-safe message only; no internal notes or staff identities)
        if (!string.IsNullOrWhiteSpace(complaint.CitizenId))
        {
            notificationsToInsert.Add(new Notification
            {
                Id = ObjectId.GenerateNewId().ToString(),
                RecipientUserId = complaint.CitizenId,
                TargetDepartmentId = null,
                TargetRole = UserRole.Citizen,
                ComplaintId = complaint.Id,
                PublicComplaintId = complaint.PublicComplaintId,
                Title = $"Complaint Rerouted: {complaint.PublicComplaintId}",
                Message = $"Your complaint {complaint.PublicComplaintId} has been transferred from {fromDepartmentName} to {toDepartmentName} for further handling.",
                IsRead = false,
                CreatedAtUtc = now
            });
        }

        if (notificationsToInsert.Count > 0)
        {
            await _context.Notifications.InsertManyAsync(notificationsToInsert);
            _logger.LogInformation(
                "Created {Count} in-app transfer notifications for complaint {PublicId} routed to {Dept}.",
                notificationsToInsert.Count, complaint.PublicComplaintId, toDepartmentName);
        }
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
            // Department-scoped fallback notification: track read per officer without hiding from peers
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

        // 1. Mark personal notifications read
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

        // 2. Mark department-scoped fallback notifications read for this officer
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

        return updatedCount;
    }

    private static FilterDefinition<Notification>? BuildUserAudienceFilter(ClaimsPrincipal user)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return null;
        }

        // Supervisors do not receive routine transfer notifications
        if (user.IsInRole(UserRole.Supervisor.ToString()))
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

        return personalFilter;
    }
}
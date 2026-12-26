using GlassDesk.Web.Domain.Entities;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace GlassDesk.Web.Data;

public class GlassDeskDbContext
{
    private readonly IMongoDatabase _database;

    public GlassDeskDbContext(IOptions<MongoDbSettings> settings)
    {
        var client = new MongoClient(settings.Value.ConnectionString);
        _database = client.GetDatabase(settings.Value.DatabaseName);
    }

    public IMongoCollection<User> Users =>
        _database.GetCollection<User>("users");

    public IMongoCollection<Department> Departments =>
        _database.GetCollection<Department>("departments");

    public IMongoCollection<Category> Categories =>
        _database.GetCollection<Category>("categories");

    public IMongoCollection<Complaint> Complaints =>
        _database.GetCollection<Complaint>("complaints");

    public IMongoCollection<ComplaintAction> ComplaintActions =>
        _database.GetCollection<ComplaintAction>("complaintActions");

    public IMongoCollection<Notification> Notifications =>
        _database.GetCollection<Notification>("notifications");

    public IMongoCollection<EvidenceAttachment> EvidenceAttachments =>
        _database.GetCollection<EvidenceAttachment>("evidenceAttachments");

    public IMongoCollection<ComplaintFeedback> ComplaintFeedbacks =>
        _database.GetCollection<ComplaintFeedback>("complaintFeedback");

    public IMongoCollection<SlaSettings> SlaSettings =>
        _database.GetCollection<SlaSettings>("slaSettings");

    public IMongoCollection<SystemAuditLog> SystemAuditLogs =>
        _database.GetCollection<SystemAuditLog>("systemAuditLogs");

    public IMongoCollection<ChatConversation> ChatConversations =>
        _database.GetCollection<ChatConversation>("chatConversations");

    public IMongoCollection<ChatMessage> ChatMessages =>
        _database.GetCollection<ChatMessage>("chatMessages");

    public IMongoCollection<ChatAttachment> ChatAttachments =>
        _database.GetCollection<ChatAttachment>("chatAttachments");

    /// <summary>
    /// Creates essential MongoDB indexes if they do not already exist.
    /// </summary>
    public async Task EnsureIndexesAsync()
    {
        // 1. Complaints indexes
        var complaintIndexBuilder = Builders<Complaint>.IndexKeys;
        var publicIdIndexModel = new CreateIndexModel<Complaint>(
            complaintIndexBuilder.Ascending(c => c.PublicComplaintId),
            new CreateIndexOptions { Unique = true, Name = "ux_complaints_public_id" }
        );
        var citizenIndexModel = new CreateIndexModel<Complaint>(
            complaintIndexBuilder.Ascending(c => c.CitizenId).Descending(c => c.CreatedAtUtc),
            new CreateIndexOptions { Name = "ix_complaints_citizen_created" }
        );
        var statusDeptIndexModel = new CreateIndexModel<Complaint>(
            complaintIndexBuilder.Ascending(c => c.Status).Ascending(c => c.AssignedDepartmentId),
            new CreateIndexOptions { Name = "ix_complaints_status_dept" }
        );
        var reviewDeadlineIndexModel = new CreateIndexModel<Complaint>(
            complaintIndexBuilder.Ascending(c => c.Status).Ascending(c => c.ReviewDeadlineUtc),
            new CreateIndexOptions { Name = "ix_complaints_review_deadline" }
        );
        var ackSlaIndexModel = new CreateIndexModel<Complaint>(
            complaintIndexBuilder.Ascending(c => c.Status).Ascending(c => c.AckDeadlineUtc),
            new CreateIndexOptions { Name = "ix_complaints_ack_sla" }
        );
        var resSlaIndexModel = new CreateIndexModel<Complaint>(
            complaintIndexBuilder.Ascending(c => c.Status).Ascending(c => c.ResolutionSlaDeadlineUtc),
            new CreateIndexOptions { Name = "ix_complaints_res_sla" }
        );
        var extractCreatedIndexModel = new CreateIndexModel<Complaint>(
            complaintIndexBuilder.Ascending(c => c.CreatedAtUtc).Ascending(c => c.PublicComplaintId),
            new CreateIndexOptions { Name = "ix_complaints_extract_created_pubid" }
        );
        var extractUpdatedIndexModel = new CreateIndexModel<Complaint>(
            complaintIndexBuilder.Ascending(c => c.UpdatedAtUtc).Ascending(c => c.PublicComplaintId),
            new CreateIndexOptions { Name = "ix_complaints_extract_updated_pubid" }
        );

        await Complaints.Indexes.CreateManyAsync(new[]
        {
            publicIdIndexModel,
            citizenIndexModel,
            statusDeptIndexModel,
            reviewDeadlineIndexModel,
            ackSlaIndexModel,
            resSlaIndexModel,
            extractCreatedIndexModel,
            extractUpdatedIndexModel
        });

        // 2. Users unique email index
        var userIndexBuilder = Builders<User>.IndexKeys;
        var emailIndexModel = new CreateIndexModel<User>(
            userIndexBuilder.Ascending(u => u.NormalizedEmail),
            new CreateIndexOptions { Unique = true, Name = "ux_users_normalized_email" }
        );

        await Users.Indexes.CreateOneAsync(emailIndexModel);

        // 3. ComplaintActions indexes
        var actionIndexBuilder = Builders<ComplaintAction>.IndexKeys;
        var actionTimelineModel = new CreateIndexModel<ComplaintAction>(
            actionIndexBuilder.Ascending(a => a.ComplaintId).Ascending(a => a.TimestampUtc),
            new CreateIndexOptions { Name = "ix_actions_complaint_timeline" }
        );
        var actionTypeTimestampModel = new CreateIndexModel<ComplaintAction>(
            actionIndexBuilder.Ascending(a => a.ActionType).Descending(a => a.TimestampUtc),
            new CreateIndexOptions { Name = "ix_actions_type_timestamp" }
        );

        await ComplaintActions.Indexes.CreateManyAsync(new[]
        {
            actionTimelineModel,
            actionTypeTimestampModel
        });

        // 4. Notifications indexes
        var notifIndexBuilder = Builders<Notification>.IndexKeys;
        var notifRecipientModel = new CreateIndexModel<Notification>(
            notifIndexBuilder.Ascending(n => n.RecipientUserId).Ascending(n => n.IsRead).Descending(n => n.CreatedAtUtc),
            new CreateIndexOptions { Name = "ix_notifications_recipient_created" }
        );
        var notifDeptModel = new CreateIndexModel<Notification>(
            notifIndexBuilder.Ascending(n => n.TargetDepartmentId).Ascending(n => n.IsRead).Descending(n => n.CreatedAtUtc),
            new CreateIndexOptions { Name = "ix_notifications_dept_created" }
        );
        var notifEventKeyModel = new CreateIndexModel<Notification>(
            notifIndexBuilder.Ascending(n => n.EventKey),
            new CreateIndexOptions { Unique = true, Sparse = true, Name = "ux_notifications_event_key" }
        );

        await Notifications.Indexes.CreateManyAsync(new[]
        {
            notifRecipientModel,
            notifDeptModel,
            notifEventKeyModel
        });

        // 5. EvidenceAttachments indexes
        var evidenceIndexBuilder = Builders<EvidenceAttachment>.IndexKeys;
        var evidenceComplaintModel = new CreateIndexModel<EvidenceAttachment>(
            evidenceIndexBuilder.Ascending(e => e.ComplaintId).Ascending(e => e.IsDeleted).Ascending(e => e.UploadedAtUtc),
            new CreateIndexOptions { Name = "ix_evidence_complaint_active" }
        );
        var evidenceResolutionModel = new CreateIndexModel<EvidenceAttachment>(
            evidenceIndexBuilder.Ascending(e => e.ComplaintId).Ascending(e => e.EvidenceType).Ascending(e => e.IsDeleted),
            new CreateIndexOptions { Name = "ix_evidence_complaint_type" }
        );

        await EvidenceAttachments.Indexes.CreateManyAsync(new[]
        {
            evidenceComplaintModel,
            evidenceResolutionModel
        });

        // 6. ComplaintFeedback unique index
        var feedbackIndexBuilder = Builders<ComplaintFeedback>.IndexKeys;
        var feedbackComplaintModel = new CreateIndexModel<ComplaintFeedback>(
            feedbackIndexBuilder.Ascending(f => f.ComplaintId),
            new CreateIndexOptions { Unique = true, Name = "ux_feedback_complaint_id" }
        );

        await ComplaintFeedbacks.Indexes.CreateOneAsync(feedbackComplaintModel);

        // 7. SlaSettings unique policy key index
        var slaIndexBuilder = Builders<SlaSettings>.IndexKeys;
        var slaPolicyKeyModel = new CreateIndexModel<SlaSettings>(
            slaIndexBuilder.Ascending(s => s.PolicyKey),
            new CreateIndexOptions { Unique = true, Name = "ux_sla_policy_key" }
        );

        await SlaSettings.Indexes.CreateOneAsync(slaPolicyKeyModel);

        // 8. SystemAuditLogs indexes
        var auditIndexBuilder = Builders<SystemAuditLog>.IndexKeys;
        var auditTimeModel = new CreateIndexModel<SystemAuditLog>(
            auditIndexBuilder.Descending(a => a.TimestampUtc),
            new CreateIndexOptions { Name = "ix_sysaudit_timestamp" }
        );
        var auditEventModel = new CreateIndexModel<SystemAuditLog>(
            auditIndexBuilder.Ascending(a => a.EventType).Descending(a => a.TimestampUtc),
            new CreateIndexOptions { Name = "ix_sysaudit_event" }
        );

        await SystemAuditLogs.Indexes.CreateManyAsync(new[]
        {
            auditTimeModel,
            auditEventModel
        });

        // 9. Case chat indexes
        var conversationIndexBuilder = Builders<ChatConversation>.IndexKeys;
        var conversationComplaintModel = new CreateIndexModel<ChatConversation>(
            conversationIndexBuilder.Ascending(c => c.ComplaintId),
            new CreateIndexOptions { Unique = true, Name = "ux_chat_conversations_complaint" }
        );
        var conversationUpdatedModel = new CreateIndexModel<ChatConversation>(
            conversationIndexBuilder.Descending(c => c.UpdatedAtUtc),
            new CreateIndexOptions { Name = "ix_chat_conversations_updated" }
        );
        var conversationCitizenModel = new CreateIndexModel<ChatConversation>(
            conversationIndexBuilder.Ascending(c => c.CitizenId).Descending(c => c.UpdatedAtUtc),
            new CreateIndexOptions { Name = "ix_chat_conversations_citizen_updated" }
        );

        await ChatConversations.Indexes.CreateManyAsync(new[]
        {
            conversationComplaintModel,
            conversationUpdatedModel,
            conversationCitizenModel
        });

        var chatMessageIndexBuilder = Builders<ChatMessage>.IndexKeys;
        var chatMessageThreadModel = new CreateIndexModel<ChatMessage>(
            chatMessageIndexBuilder.Ascending(m => m.ConversationId).Ascending(m => m.Id),
            new CreateIndexOptions { Name = "ix_chat_messages_conversation_id" }
        );
        var chatMessageUnreadCitizenModel = new CreateIndexModel<ChatMessage>(
            chatMessageIndexBuilder.Ascending(m => m.ConversationId)
                .Ascending(m => m.SenderRole)
                .Ascending(m => m.ReadByCitizenAtUtc),
            new CreateIndexOptions { Name = "ix_chat_messages_unread_citizen" }
        );
        var chatMessageUnreadStaffModel = new CreateIndexModel<ChatMessage>(
            chatMessageIndexBuilder.Ascending(m => m.ConversationId)
                .Ascending(m => m.SenderRole)
                .Ascending(m => m.ReadByStaffAtUtc),
            new CreateIndexOptions { Name = "ix_chat_messages_unread_staff" }
        );

        await ChatMessages.Indexes.CreateManyAsync(new[]
        {
            chatMessageThreadModel,
            chatMessageUnreadCitizenModel,
            chatMessageUnreadStaffModel
        });

        var chatAttachmentIndexBuilder = Builders<ChatAttachment>.IndexKeys;
        var chatAttachmentMessageModel = new CreateIndexModel<ChatAttachment>(
            chatAttachmentIndexBuilder.Ascending(a => a.MessageId).Ascending(a => a.UploadedAtUtc),
            new CreateIndexOptions { Name = "ix_chat_attachments_message" }
        );
        var chatAttachmentConversationModel = new CreateIndexModel<ChatAttachment>(
            chatAttachmentIndexBuilder.Ascending(a => a.ConversationId).Descending(a => a.UploadedAtUtc),
            new CreateIndexOptions { Name = "ix_chat_attachments_conversation" }
        );

        await ChatAttachments.Indexes.CreateManyAsync(new[]
        {
            chatAttachmentMessageModel,
            chatAttachmentConversationModel
        });
    }
}
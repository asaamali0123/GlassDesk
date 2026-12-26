using System.Security.Claims;
using System.Text.RegularExpressions;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Services.Interfaces;
using GlassDesk.Web.Services.Validation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Services.Implementations;

public class ChatService : IChatService
{
    public const int MaxMessageLength = 2000;

    private const int PreviewMaxLength = 140;
    private const int SearchResultLimit = 30;

    private readonly GlassDeskDbContext _context;
    private readonly IProtectedEvidenceStorage _storage;
    private readonly EvidenceStorageSettings _settings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ChatService> _logger;

    public ChatService(
        GlassDeskDbContext context,
        IProtectedEvidenceStorage storage,
        IOptions<EvidenceStorageSettings> settings,
        TimeProvider timeProvider,
        ILogger<ChatService> logger)
    {
        _context = context;
        _storage = storage;
        _settings = settings.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<WorkflowResult<ChatInboxResult>> GetInboxAsync(
        string? query,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default)
    {
        var actor = ResolveActor(user);
        if (actor == null)
        {
            return WorkflowResult<ChatInboxResult>.Fail("Unauthorized: Your account cannot access case chat.");
        }

        var accessibleComplaints = await _context.Complaints
            .Find(BuildAccessibleComplaintFilter(actor))
            .SortByDescending(c => c.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var accessibleIds = accessibleComplaints.Select(c => c.Id).ToList();
        var conversations = accessibleIds.Count == 0
            ? new List<ChatConversation>()
            : await _context.ChatConversations
                .Find(Builders<ChatConversation>.Filter.In(c => c.ComplaintId, accessibleIds))
                .SortByDescending(c => c.UpdatedAtUtc)
                .ToListAsync(cancellationToken);

        var complaintById = accessibleComplaints.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var conversationByComplaintId = conversations.ToDictionary(c => c.ComplaintId, StringComparer.Ordinal);
        var conversationIdByComplaintId = conversationByComplaintId.ToDictionary(kv => kv.Key, kv => kv.Value.Id, StringComparer.Ordinal);

        var inboxItems = new List<ChatInboxItem>();
        foreach (var conversation in conversations)
        {
            if (!complaintById.TryGetValue(conversation.ComplaintId, out var complaint))
            {
                continue;
            }

            var unreadCount = await CountUnreadAsync(conversation.Id, actor.Role, cancellationToken);
            inboxItems.Add(new ChatInboxItem(conversation, complaint, unreadCount));
        }

        var searchResults = new List<ChatSearchResult>();
        var startableCases = new List<ChatSearchResult>();
        var hasSearched = false;
        string? searchError = null;

        if (actor.Role == UserRole.Citizen)
        {
            // Citizens do not search other people's credentials. They start a thread on one of their own cases.
            startableCases = accessibleComplaints
                .Where(c => !conversationByComplaintId.ContainsKey(c.Id))
                .Take(SearchResultLimit)
                .Select(c => new ChatSearchResult(c, null))
                .ToList();
        }
        else
        {
            var trimmedQuery = query?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmedQuery))
            {
                hasSearched = true;

                if (trimmedQuery.Length < 2)
                {
                    searchError = "Enter at least 2 characters to search by citizen credential or complaint reference.";
                }
                else if (trimmedQuery.Length > 120)
                {
                    searchError = "Search query is too long. Use at most 120 characters.";
                }
                else
                {
                    var escapedQuery = Regex.Escape(trimmedQuery);
                    var regex = new BsonRegularExpression(escapedQuery, "i");
                    var complaintFilter = Builders<Complaint>.Filter;

                    FilterDefinition<Complaint> textFilter = complaintFilter.Or(
                        complaintFilter.Regex(c => c.CitizenEmail, regex),
                        complaintFilter.Regex(c => c.CitizenFullName, regex),
                        complaintFilter.Regex(c => c.PublicComplaintId, regex),
                        complaintFilter.Eq(c => c.CitizenId, trimmedQuery));

                    var matches = await _context.Complaints
                        .Find(complaintFilter.And(BuildAccessibleComplaintFilter(actor), textFilter))
                        .SortByDescending(c => c.CreatedAtUtc)
                        .Limit(SearchResultLimit)
                        .ToListAsync(cancellationToken);

                    searchResults = matches
                        .Select(c => new ChatSearchResult(
                            c,
                            conversationIdByComplaintId.TryGetValue(c.Id, out var conversationId) ? conversationId : null))
                        .ToList();
                }
            }
        }

        return WorkflowResult<ChatInboxResult>.Ok(new ChatInboxResult(
            inboxItems,
            searchResults,
            startableCases,
            hasSearched,
            searchError));
    }

    public async Task<WorkflowResult<ChatThreadResult>> GetOrCreateConversationAsync(
        string complaintId,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default)
    {
        var actor = ResolveActor(user);
        if (actor == null)
        {
            return WorkflowResult<ChatThreadResult>.Fail("Unauthorized: Your account cannot access case chat.");
        }

        var complaint = await FindComplaintSafelyAsync(complaintId);
        if (complaint == null)
        {
            return WorkflowResult<ChatThreadResult>.Fail("Complaint was not found.");
        }

        if (!ChatAccessPolicy.CanAccess(complaint, actor.Role, actor.UserId, actor.DepartmentId, out var denialReason))
        {
            return WorkflowResult<ChatThreadResult>.Fail(denialReason ?? "Unauthorized: You cannot chat about this complaint.");
        }

        var conversation = await _context.ChatConversations
            .Find(c => c.ComplaintId == complaint.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (conversation == null)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var newConversation = new ChatConversation
            {
                Id = ObjectId.GenerateNewId().ToString(),
                ComplaintId = complaint.Id,
                PublicComplaintId = complaint.PublicComplaintId,
                CitizenId = complaint.CitizenId,
                CitizenName = complaint.CitizenFullName,
                CitizenEmail = complaint.CitizenEmail,
                Subject = complaint.Title,
                CreatedByUserId = actor.UserId,
                CreatedByRole = actor.Role,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };

            try
            {
                await _context.ChatConversations.InsertOneAsync(newConversation, cancellationToken: cancellationToken);
                conversation = newConversation;
            }
            catch (MongoWriteException)
            {
                // A unique index on ComplaintId protects against two participants starting at the same time.
                conversation = await _context.ChatConversations
                    .Find(c => c.ComplaintId == complaint.Id)
                    .FirstOrDefaultAsync(cancellationToken);

                if (conversation == null)
                {
                    return WorkflowResult<ChatThreadResult>.Fail("Could not start the case conversation. Please try again.");
                }
            }
        }

        var messages = await LoadMessageBundlesAsync(conversation.Id, afterMessageId: null, cancellationToken);
        return WorkflowResult<ChatThreadResult>.Ok(new ChatThreadResult(conversation, complaint, messages));
    }

    public async Task<WorkflowResult<ChatThreadResult>> GetConversationAsync(
        string conversationId,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default)
    {
        var resolved = await ResolveAuthorizedThreadAsync(conversationId, user, cancellationToken);
        if (!resolved.Success)
        {
            return WorkflowResult<ChatThreadResult>.Fail(resolved.ErrorMessage ?? "Conversation was not found.");
        }

        var (conversation, complaint, actor) = resolved.Value!;
        var messages = await LoadMessageBundlesAsync(conversation.Id, afterMessageId: null, cancellationToken);
        await MarkReadAsync(conversation.Id, actor!, cancellationToken);

        return WorkflowResult<ChatThreadResult>.Ok(new ChatThreadResult(conversation, complaint, messages));
    }

    public async Task<WorkflowResult<ChatMessageBundle>> SendMessageAsync(
        string conversationId,
        string? body,
        IReadOnlyList<IFormFile>? files,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default)
    {
        var resolved = await ResolveAuthorizedThreadAsync(conversationId, user, cancellationToken);
        if (!resolved.Success)
        {
            return WorkflowResult<ChatMessageBundle>.Fail(resolved.ErrorMessage ?? "Conversation was not found.");
        }

        var (conversation, complaint, actor) = resolved.Value!;
        var uploadFiles = files?.Where(f => f != null).ToList() ?? new List<IFormFile>();
        var cleanBody = (body ?? string.Empty).Trim();

        if (cleanBody.Length > MaxMessageLength)
        {
            return WorkflowResult<ChatMessageBundle>.Fail(
                $"Validation error: A message can contain at most {MaxMessageLength} characters.");
        }

        if (cleanBody.Length == 0 && uploadFiles.Count == 0)
        {
            return WorkflowResult<ChatMessageBundle>.Fail("Write a message or attach at least one evidence file.");
        }

        var batchCheck = ProtectedFileValidation.ValidateBatch(
            uploadFiles,
            _settings.MaxFilesPerRequest,
            _settings.MaxFileSizeBytes,
            batchScope: "message");

        if (!batchCheck.Success)
        {
            return WorkflowResult<ChatMessageBundle>.Fail(batchCheck.ErrorMessage ?? "Invalid evidence file.");
        }

        var prepared = new List<(IFormFile File, string SanitizedName, string NormalizedExt, string VerifiedMime)>();
        foreach (var file in uploadFiles)
        {
            var validated = ProtectedFileValidation.ValidateSingleFile(file, _settings.MaxFileSizeBytes);
            if (!validated.Success)
            {
                return WorkflowResult<ChatMessageBundle>.Fail(validated.ErrorMessage ?? "Invalid evidence file.");
            }

            prepared.Add((file, validated.Value.SanitizedName, validated.Value.NormalizedExt, validated.Value.VerifiedMime));
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var messageId = ObjectId.GenerateNewId().ToString();
        var savedPaths = new List<string>();
        var attachments = new List<ChatAttachment>();
        var message = new ChatMessage
        {
            Id = messageId,
            ConversationId = conversation.Id,
            ComplaintId = complaint.Id,
            SenderUserId = actor!.UserId,
            SenderName = actor.Name,
            SenderRole = actor.Role,
            Body = cleanBody,
            CreatedAtUtc = now
        };

        var messageInserted = false;

        try
        {
            foreach (var item in prepared)
            {
                await using var stream = item.File.OpenReadStream();
                var (storedFileName, relativeStoragePath, sha256Hash) = await _storage.SaveFileAsync(
                    complaint.Id,
                    stream,
                    item.NormalizedExt,
                    cancellationToken);

                savedPaths.Add(relativeStoragePath);
                attachments.Add(new ChatAttachment
                {
                    Id = ObjectId.GenerateNewId().ToString(),
                    ConversationId = conversation.Id,
                    MessageId = messageId,
                    ComplaintId = complaint.Id,
                    OriginalFileName = item.SanitizedName,
                    StoredFileName = storedFileName,
                    RelativeStoragePath = relativeStoragePath,
                    ContentType = item.VerifiedMime,
                    FileExtension = item.NormalizedExt,
                    FileSizeBytes = item.File.Length,
                    Sha256Hash = sha256Hash,
                    UploadedByUserId = actor.UserId,
                    UploadedByName = actor.Name,
                    UploadedByRole = actor.Role,
                    UploadedAtUtc = now
                });
            }

            await _context.ChatMessages.InsertOneAsync(message, cancellationToken: cancellationToken);
            messageInserted = true;

            if (attachments.Count > 0)
            {
                await _context.ChatAttachments.InsertManyAsync(attachments, cancellationToken: cancellationToken);
            }

            var preview = BuildPreview(cleanBody, attachments.Count);
            await _context.ChatConversations.UpdateOneAsync(
                c => c.Id == conversation.Id,
                Builders<ChatConversation>.Update
                    .Set(c => c.UpdatedAtUtc, now)
                    .Set(c => c.LastMessageAtUtc, now)
                    .Set(c => c.LastMessagePreview, preview)
                    .Set(c => c.LastMessageSenderRole, actor.Role),
                cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            CleanupFiles(savedPaths);
            if (messageInserted)
            {
                await RollBackMessageAsync(messageId, CancellationToken.None);
            }
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to send chat message for conversation {ConversationId} on complaint {PublicComplaintId}. Rolling back.",
                conversation.Id,
                complaint.PublicComplaintId);
            CleanupFiles(savedPaths);
            if (messageInserted)
            {
                await RollBackMessageAsync(messageId, CancellationToken.None);
            }

            return WorkflowResult<ChatMessageBundle>.Fail(
                "An error occurred while sending the message or storing the evidence files. Please try again.");
        }

        _logger.LogInformation(
            "Chat message {MessageId} sent by {Role} in conversation {ConversationId} for complaint {PublicComplaintId} with {AttachmentCount} attachment(s).",
            messageId,
            actor.Role,
            conversation.Id,
            complaint.PublicComplaintId,
            attachments.Count);

        return WorkflowResult<ChatMessageBundle>.Ok(new ChatMessageBundle(message, attachments));
    }

    public async Task<WorkflowResult<List<ChatMessageBundle>>> GetMessagesAfterAsync(
        string conversationId,
        string? afterMessageId,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default)
    {
        var resolved = await ResolveAuthorizedThreadAsync(conversationId, user, cancellationToken);
        if (!resolved.Success)
        {
            return WorkflowResult<List<ChatMessageBundle>>.Fail(resolved.ErrorMessage ?? "Conversation was not found.");
        }

        var (conversation, _, actor) = resolved.Value!;

        string? validAfter = null;
        if (!string.IsNullOrWhiteSpace(afterMessageId))
        {
            if (!ObjectId.TryParse(afterMessageId, out _))
            {
                return WorkflowResult<List<ChatMessageBundle>>.Fail("Invalid message cursor.");
            }
            validAfter = afterMessageId;
        }

        var messages = await LoadMessageBundlesAsync(conversation.Id, validAfter, cancellationToken);
        await MarkReadAsync(conversation.Id, actor!, cancellationToken);
        return WorkflowResult<List<ChatMessageBundle>>.Ok(messages);
    }

    public async Task<ChatAttachmentDownloadResult> GetAuthorizedAttachmentDownloadAsync(
        string attachmentId,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(attachmentId) || !ObjectId.TryParse(attachmentId, out _))
        {
            return new ChatAttachmentDownloadResult(false, StatusCodes.Status404NotFound, "Chat evidence attachment was not found.", null, null, null);
        }

        var attachment = await _context.ChatAttachments
            .Find(a => a.Id == attachmentId)
            .FirstOrDefaultAsync(cancellationToken);

        if (attachment == null)
        {
            return new ChatAttachmentDownloadResult(false, StatusCodes.Status404NotFound, "Chat evidence attachment was not found.", null, null, null);
        }

        var actor = ResolveActor(user);
        if (actor == null)
        {
            return new ChatAttachmentDownloadResult(false, StatusCodes.Status403Forbidden, "Unauthorized: Your account cannot access case chat.", null, null, null);
        }

        var conversation = await _context.ChatConversations
            .Find(c => c.Id == attachment.ConversationId)
            .FirstOrDefaultAsync(cancellationToken);

        if (conversation == null)
        {
            return new ChatAttachmentDownloadResult(false, StatusCodes.Status404NotFound, "The parent conversation was not found.", null, null, null);
        }

        var complaint = await _context.Complaints
            .Find(c => c.Id == conversation.ComplaintId)
            .FirstOrDefaultAsync(cancellationToken);

        if (complaint == null)
        {
            return new ChatAttachmentDownloadResult(false, StatusCodes.Status404NotFound, "Associated complaint was not found.", null, null, null);
        }

        if (!ChatAccessPolicy.CanAccess(complaint, actor.Role, actor.UserId, actor.DepartmentId, out var denialReason))
        {
            return new ChatAttachmentDownloadResult(false, StatusCodes.Status403Forbidden, denialReason, null, null, null);
        }

        var stream = _storage.OpenRead(attachment.RelativeStoragePath);
        if (stream == null)
        {
            _logger.LogError(
                "Missing physical chat evidence file for attachment {AttachmentId} on complaint {PublicComplaintId}.",
                attachment.Id,
                complaint.PublicComplaintId);
            return new ChatAttachmentDownloadResult(
                false,
                StatusCodes.Status404NotFound,
                "The requested chat evidence file is no longer available in protected storage.",
                null,
                null,
                null);
        }

        return new ChatAttachmentDownloadResult(
            true,
            StatusCodes.Status200OK,
            null,
            stream,
            attachment.ContentType,
            attachment.OriginalFileName);
    }

    private async Task<WorkflowResult<(ChatConversation Conversation, Complaint Complaint, ChatActor? Actor)>> ResolveAuthorizedThreadAsync(
        string conversationId,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var actor = ResolveActor(user);
        if (actor == null)
        {
            return WorkflowResult<(ChatConversation, Complaint, ChatActor?)>.Fail(
                "Unauthorized: Your account cannot access case chat.");
        }

        if (string.IsNullOrWhiteSpace(conversationId) || !ObjectId.TryParse(conversationId, out _))
        {
            return WorkflowResult<(ChatConversation, Complaint, ChatActor?)>.Fail("Conversation was not found.");
        }

        var conversation = await _context.ChatConversations
            .Find(c => c.Id == conversationId)
            .FirstOrDefaultAsync(cancellationToken);

        if (conversation == null)
        {
            return WorkflowResult<(ChatConversation, Complaint, ChatActor?)>.Fail("Conversation was not found.");
        }

        var complaint = await _context.Complaints
            .Find(c => c.Id == conversation.ComplaintId)
            .FirstOrDefaultAsync(cancellationToken);

        if (complaint == null)
        {
            return WorkflowResult<(ChatConversation, Complaint, ChatActor?)>.Fail("Associated complaint was not found.");
        }

        if (!ChatAccessPolicy.CanAccess(complaint, actor.Role, actor.UserId, actor.DepartmentId, out var denialReason))
        {
            return WorkflowResult<(ChatConversation, Complaint, ChatActor?)>.Fail(
                denialReason ?? "Unauthorized: You cannot access this conversation.");
        }

        return WorkflowResult<(ChatConversation, Complaint, ChatActor?)>.Ok((conversation, complaint, actor));
    }

    private FilterDefinition<Complaint> BuildAccessibleComplaintFilter(ChatActor actor)
    {
        var filter = Builders<Complaint>.Filter;
        return actor.Role switch
        {
            UserRole.Citizen => filter.Eq(c => c.CitizenId, actor.UserId),
            UserRole.VerificationOfficer => filter.In(c => c.Status, ChatAccessPolicy.VerificationStatuses),
            UserRole.DepartmentOfficer when !string.IsNullOrWhiteSpace(actor.DepartmentId) =>
                filter.Eq(c => c.AssignedDepartmentId, actor.DepartmentId),
            _ => filter.Eq(c => c.PublicComplaintId, "__no_case_chat_access__")
        };
    }

    private async Task<List<ChatMessageBundle>> LoadMessageBundlesAsync(
        string conversationId,
        string? afterMessageId,
        CancellationToken cancellationToken)
    {
        var filterBuilder = Builders<ChatMessage>.Filter;
        var filter = filterBuilder.Eq(m => m.ConversationId, conversationId);

        if (!string.IsNullOrWhiteSpace(afterMessageId))
        {
            filter = filterBuilder.And(filter, filterBuilder.Gt(m => m.Id, afterMessageId));
        }

        var messages = await _context.ChatMessages
            .Find(filter)
            .SortBy(m => m.Id)
            .ToListAsync(cancellationToken);

        if (messages.Count == 0)
        {
            return new List<ChatMessageBundle>();
        }

        var messageIds = messages.Select(m => m.Id).ToList();
        var attachments = await _context.ChatAttachments
            .Find(Builders<ChatAttachment>.Filter.In(a => a.MessageId, messageIds))
            .SortBy(a => a.UploadedAtUtc)
            .ToListAsync(cancellationToken);

        var attachmentsByMessage = attachments
            .GroupBy(a => a.MessageId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        return messages
            .Select(m => new ChatMessageBundle(
                m,
                attachmentsByMessage.TryGetValue(m.Id, out var items) ? items : new List<ChatAttachment>()))
            .ToList();
    }

    private async Task MarkReadAsync(string conversationId, ChatActor actor, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var filterBuilder = Builders<ChatMessage>.Filter;

        FilterDefinition<ChatMessage> unreadFilter;
        UpdateDefinition<ChatMessage> update;

        if (actor.Role == UserRole.Citizen)
        {
            unreadFilter = filterBuilder.And(
                filterBuilder.Eq(m => m.ConversationId, conversationId),
                filterBuilder.Ne(m => m.SenderRole, UserRole.Citizen),
                filterBuilder.Eq(m => m.ReadByCitizenAtUtc, null));
            update = Builders<ChatMessage>.Update.Set(m => m.ReadByCitizenAtUtc, now);
        }
        else
        {
            unreadFilter = filterBuilder.And(
                filterBuilder.Eq(m => m.ConversationId, conversationId),
                filterBuilder.Eq(m => m.SenderRole, UserRole.Citizen),
                filterBuilder.Eq(m => m.ReadByStaffAtUtc, null));
            update = Builders<ChatMessage>.Update.Set(m => m.ReadByStaffAtUtc, now);
        }

        await _context.ChatMessages.UpdateManyAsync(unreadFilter, update, cancellationToken: cancellationToken);
    }

    private async Task<int> CountUnreadAsync(string conversationId, UserRole role, CancellationToken cancellationToken)
    {
        var filterBuilder = Builders<ChatMessage>.Filter;
        FilterDefinition<ChatMessage> filter;

        if (role == UserRole.Citizen)
        {
            filter = filterBuilder.And(
                filterBuilder.Eq(m => m.ConversationId, conversationId),
                filterBuilder.Ne(m => m.SenderRole, UserRole.Citizen),
                filterBuilder.Eq(m => m.ReadByCitizenAtUtc, null));
        }
        else
        {
            filter = filterBuilder.And(
                filterBuilder.Eq(m => m.ConversationId, conversationId),
                filterBuilder.Eq(m => m.SenderRole, UserRole.Citizen),
                filterBuilder.Eq(m => m.ReadByStaffAtUtc, null));
        }

        return (int)await _context.ChatMessages.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
    }

    private async Task<Complaint?> FindComplaintSafelyAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var complaint = await _context.Complaints
            .Find(c => c.PublicComplaintId == id)
            .FirstOrDefaultAsync();

        if (complaint == null && ObjectId.TryParse(id, out _))
        {
            complaint = await _context.Complaints
                .Find(c => c.Id == id)
                .FirstOrDefaultAsync();
        }

        return complaint;
    }

    private async Task RollBackMessageAsync(string messageId, CancellationToken cancellationToken)
    {
        try
        {
            await _context.ChatAttachments.DeleteManyAsync(
                Builders<ChatAttachment>.Filter.Eq(a => a.MessageId, messageId),
                cancellationToken);
            await _context.ChatMessages.DeleteOneAsync(
                Builders<ChatMessage>.Filter.Eq(m => m.Id, messageId),
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Rollback cleanup failed for chat message {MessageId}.", messageId);
        }
    }

    private void CleanupFiles(IEnumerable<string> relativePaths)
    {
        foreach (var path in relativePaths)
        {
            try
            {
                _storage.DeleteIfExists(path);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Rollback cleanup failed for protected chat evidence path.");
            }
        }
    }

    private static string BuildPreview(string body, int attachmentCount)
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            var singleLine = Regex.Replace(body, @"\s+", " ").Trim();
            if (singleLine.Length <= PreviewMaxLength)
            {
                return singleLine;
            }
            return singleLine[..(PreviewMaxLength - 3)] + "...";
        }

        return attachmentCount == 1
            ? "Shared 1 evidence file."
            : $"Shared {attachmentCount} evidence files.";
    }

    private static ChatActor? ResolveActor(ClaimsPrincipal user)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        var roleValue = user.FindFirstValue(ClaimTypes.Role);

        if (string.IsNullOrWhiteSpace(userId) ||
            string.IsNullOrWhiteSpace(roleValue) ||
            !Enum.TryParse<UserRole>(roleValue, out var role) ||
            !ChatAccessPolicy.IsSupportedRole(role))
        {
            return null;
        }

        var name = user.Identity?.Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = role.ToString();
        }

        return new ChatActor(userId, name, role, user.FindFirstValue("DepartmentId"));
    }

    private sealed record ChatActor(string UserId, string Name, UserRole Role, string? DepartmentId);
}

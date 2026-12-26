using System.Security.Claims;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using Microsoft.AspNetCore.Http;

namespace GlassDesk.Web.Services.Interfaces;

public record ChatInboxItem(ChatConversation Conversation, Complaint Complaint, int UnreadCount);

public record ChatSearchResult(Complaint Complaint, string? ConversationId);

public record ChatInboxResult(
    List<ChatInboxItem> Conversations,
    List<ChatSearchResult> SearchResults,
    List<ChatSearchResult> StartableCases,
    bool HasSearched,
    string? SearchError);

public record ChatMessageBundle(ChatMessage Message, List<ChatAttachment> Attachments);

public record ChatThreadResult(
    ChatConversation Conversation,
    Complaint Complaint,
    List<ChatMessageBundle> Messages);

public record ChatAttachmentDownloadResult(
    bool Success,
    int StatusCode,
    string? ErrorMessage,
    Stream? FileStream,
    string? ContentType,
    string? DownloadFileName);

/// <summary>
/// Case chat between citizens and verification/department officers.
/// All reads and writes are authorized against the parent complaint on every request.
/// </summary>
public interface IChatService
{
    Task<WorkflowResult<ChatInboxResult>> GetInboxAsync(
        string? query,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default);

    Task<WorkflowResult<ChatThreadResult>> GetOrCreateConversationAsync(
        string complaintId,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default);

    Task<WorkflowResult<ChatThreadResult>> GetConversationAsync(
        string conversationId,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default);

    Task<WorkflowResult<ChatMessageBundle>> SendMessageAsync(
        string conversationId,
        string? body,
        IReadOnlyList<IFormFile>? files,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default);

    Task<WorkflowResult<List<ChatMessageBundle>>> GetMessagesAfterAsync(
        string conversationId,
        string? afterMessageId,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default);

    Task<ChatAttachmentDownloadResult> GetAuthorizedAttachmentDownloadAsync(
        string attachmentId,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default);
}

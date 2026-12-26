using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using GlassDesk.Web.Services.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace GlassDesk.Web.Controllers;

[Authorize(Roles = "Citizen,VerificationOfficer,DepartmentOfficer")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ChatController : Controller
{
    private readonly IChatService _chatService;
    private readonly EvidenceStorageSettings _storageSettings;

    public ChatController(IChatService chatService, IOptions<EvidenceStorageSettings> storageSettings)
    {
        _chatService = chatService;
        _storageSettings = storageSettings.Value;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? q, CancellationToken cancellationToken)
    {
        var result = await _chatService.GetInboxAsync(q, User, cancellationToken);
        if (!result.Success || result.Value == null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Case chat is unavailable for your account.";
            return RedirectToAction("Index", "Home");
        }

        var role = GetCurrentRole();
        var isStaff = role.HasValue && ChatAccessPolicy.IsStaff(role.Value);
        var inbox = result.Value;

        var model = new ChatIndexViewModel
        {
            Query = q?.Trim(),
            IsStaff = isStaff,
            HasSearched = inbox.HasSearched,
            SearchError = inbox.SearchError,
            RoleLabel = role.HasValue ? ChatDisplay.RoleLabel(role.Value) : "User",
            ScopeHint = BuildScopeHint(role),
            Conversations = inbox.Conversations
                .Select(item => new ChatConversationListItemViewModel
                {
                    ConversationId = item.Conversation.Id,
                    PublicComplaintId = item.Complaint.PublicComplaintId,
                    Subject = item.Complaint.Title,
                    CitizenName = item.Complaint.CitizenFullName,
                    CitizenEmail = item.Complaint.CitizenEmail,
                    CounterpartyLine = BuildCounterpartyLine(item.Complaint, isStaff),
                    LastMessagePreview = item.Conversation.LastMessagePreview,
                    UpdatedAtUtc = item.Conversation.LastMessageAtUtc ?? item.Conversation.UpdatedAtUtc,
                    UnreadCount = item.UnreadCount,
                    Status = item.Complaint.Status,
                    StatusLabel = ChatDisplay.StatusLabel(item.Complaint.Status),
                    StatusBadgeClass = ChatDisplay.StatusBadgeClass(item.Complaint.Status),
                    Initials = BuildInitials(
                        isStaff ? item.Complaint.CitizenFullName : item.Complaint.AssignedDepartmentName ?? "Verification Desk",
                        isStaff ? "CT" : "GD")
                })
                .ToList(),
            SearchResults = inbox.SearchResults.Select(MapCase).ToList(),
            StartableCases = inbox.StartableCases.Select(MapCase).ToList()
        };

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Start(string complaintId, CancellationToken cancellationToken)
    {
        var result = await _chatService.GetOrCreateConversationAsync(complaintId, User, cancellationToken);
        if (!result.Success || result.Value == null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Could not open the case conversation.";
            return RedirectToAction(nameof(Index));
        }

        return RedirectToAction(nameof(Conversation), new { id = result.Value.Conversation.Id });
    }

    [HttpGet]
    public async Task<IActionResult> Conversation(string id, CancellationToken cancellationToken)
    {
        var result = await _chatService.GetConversationAsync(id, User, cancellationToken);
        if (!result.Success || result.Value == null)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Conversation was not found.";
            return RedirectToAction(nameof(Index));
        }

        var thread = result.Value;
        var role = GetCurrentRole() ?? UserRole.Citizen;
        var isStaff = ChatAccessPolicy.IsStaff(role);
        var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var canReviewInVerification = thread.Complaint.Status == ComplaintStatus.Submitted ||
                                      thread.Complaint.Status == ComplaintStatus.UnderVerification;

        var model = new ChatConversationViewModel
        {
            ConversationId = thread.Conversation.Id,
            PublicComplaintId = thread.Complaint.PublicComplaintId,
            Subject = thread.Complaint.Title,
            CitizenName = thread.Complaint.CitizenFullName,
            CitizenEmail = thread.Complaint.CitizenEmail,
            CategoryName = thread.Complaint.CategoryName,
            ApproximateArea = thread.Complaint.ApproximateArea,
            AssignedDepartmentName = thread.Complaint.AssignedDepartmentName ?? string.Empty,
            Status = thread.Complaint.Status,
            StatusLabel = ChatDisplay.StatusLabel(thread.Complaint.Status),
            StatusBadgeClass = ChatDisplay.StatusBadgeClass(thread.Complaint.Status),
            ViewerUserId = currentUserId,
            ViewerRoleLabel = ChatDisplay.RoleLabel(role),
            ViewerIsStaff = isStaff,
            CounterpartyLine = BuildCounterpartyLine(thread.Complaint, isStaff),
            Initials = BuildInitials(
                isStaff ? thread.Complaint.CitizenFullName : thread.Complaint.AssignedDepartmentName ?? "Verification Desk",
                isStaff ? "CT" : "GD"),
            CaseDetailsUrl = role switch
            {
                UserRole.Citizen => Url.Action("Details", "Citizen", new { id = thread.Complaint.PublicComplaintId }),
                UserRole.DepartmentOfficer => Url.Action("Details", "Department", new { id = thread.Complaint.PublicComplaintId }),
                UserRole.VerificationOfficer when canReviewInVerification =>
                    Url.Action("Review", "Verification", new { id = thread.Complaint.PublicComplaintId }),
                _ => null
            },
            Messages = thread.Messages.Select(bundle => MapMessage(bundle, currentUserId)).ToList(),
            MaxMessageLength = ChatService.MaxMessageLength,
            MaxFilesPerMessage = _storageSettings.MaxFilesPerRequest,
            MaxFileSizeBytes = _storageSettings.MaxFileSizeBytes,
            MaxFileSizeMb = Math.Max(1, _storageSettings.MaxFileSizeBytes / (1024 * 1024)),
            AllowedExtensionsLabel = ProtectedFileValidation.AllowedExtensionsLabel,
            SendUrl = Url.Action(nameof(Send)) ?? "/Chat/Send",
            MessagesUrl = Url.Action(nameof(Messages)) ?? "/Chat/Messages"
        };

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(EvidenceStorageSettings.DefaultMaxMultipartRequestBodyBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = EvidenceStorageSettings.DefaultMaxMultipartRequestBodyBytes)]
    public async Task<IActionResult> Send(
        string conversationId,
        string? body,
        List<IFormFile>? files,
        CancellationToken cancellationToken)
    {
        var result = await _chatService.SendMessageAsync(conversationId, body, files, User, cancellationToken);

        if (IsAjaxRequest())
        {
            if (!result.Success || result.Value == null)
            {
                var error = result.ErrorMessage ?? "Message could not be sent.";
                return new JsonResult(new { success = false, error })
                {
                    StatusCode = MapFailureStatusCode(error)
                };
            }

            var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
            return Json(new { success = true, message = MapMessage(result.Value, currentUserId) });
        }

        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Message could not be sent.";
        }
        else
        {
            TempData["SuccessMessage"] = "Message sent.";
        }

        return RedirectToAction(nameof(Conversation), new { id = conversationId });
    }

    [HttpGet]
    public async Task<IActionResult> Messages(string conversationId, string? after, CancellationToken cancellationToken)
    {
        var result = await _chatService.GetMessagesAfterAsync(conversationId, after, User, cancellationToken);
        if (!result.Success || result.Value == null)
        {
            var error = result.ErrorMessage ?? "Messages could not be loaded.";
            return new JsonResult(new { success = false, error })
            {
                StatusCode = MapFailureStatusCode(error)
            };
        }

        var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var messages = result.Value.Select(bundle => MapMessage(bundle, currentUserId)).ToList();
        return Json(new { success = true, messages });
    }

    [HttpGet]
    public async Task<IActionResult> Attachment(string id, CancellationToken cancellationToken)
    {
        var result = await _chatService.GetAuthorizedAttachmentDownloadAsync(id, User, cancellationToken);
        if (!result.Success || result.FileStream == null)
        {
            if (result.StatusCode == StatusCodes.Status403Forbidden)
            {
                return Forbid();
            }

            return NotFound(result.ErrorMessage ?? "Chat evidence attachment was not found.");
        }

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.FileStream, result.ContentType ?? "application/octet-stream", result.DownloadFileName);
    }

    private ChatCaseViewModel MapCase(ChatSearchResult item)
    {
        var complaint = item.Complaint;
        return new ChatCaseViewModel
        {
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            Title = complaint.Title,
            CitizenName = complaint.CitizenFullName,
            CitizenEmail = complaint.CitizenEmail,
            CitizenId = complaint.CitizenId,
            CategoryName = complaint.CategoryName,
            ApproximateArea = complaint.ApproximateArea,
            AssignedDepartmentName = complaint.AssignedDepartmentName ?? string.Empty,
            Status = complaint.Status,
            StatusLabel = ChatDisplay.StatusLabel(complaint.Status),
            StatusBadgeClass = ChatDisplay.StatusBadgeClass(complaint.Status),
            CreatedAtUtc = complaint.CreatedAtUtc,
            ConversationId = item.ConversationId
        };
    }

    private ChatMessageViewModel MapMessage(ChatMessageBundle bundle, string currentUserId)
    {
        var message = bundle.Message;
        return new ChatMessageViewModel
        {
            Id = message.Id,
            SenderUserId = message.SenderUserId,
            SenderName = message.SenderName,
            SenderRole = message.SenderRole,
            SenderRoleLabel = ChatDisplay.RoleLabel(message.SenderRole),
            Body = message.Body,
            CreatedAtUtc = message.CreatedAtUtc,
            CreatedAtDisplay = message.CreatedAtUtc.ToString("MMM dd, HH:mm") + " UTC",
            IsOwnMessage = string.Equals(message.SenderUserId, currentUserId, StringComparison.Ordinal),
            Attachments = bundle.Attachments.Select(attachment => new ChatAttachmentViewModel
            {
                Id = attachment.Id,
                OriginalFileName = attachment.OriginalFileName,
                ContentType = attachment.ContentType,
                FormattedFileSize = ChatDisplay.FormatFileSize(attachment.FileSizeBytes),
                DownloadUrl = Url?.Action(nameof(Attachment), "Chat", new { id = attachment.Id })
                              ?? $"/Chat/Attachment/{attachment.Id}"
            }).ToList()
        };
    }

    private UserRole? GetCurrentRole()
    {
        var roleValue = User.FindFirstValue(ClaimTypes.Role);
        return Enum.TryParse<UserRole>(roleValue, out var role) ? role : null;
    }

    private bool IsAjaxRequest()
    {
        var requestedWith = Request.Headers["X-Requested-With"].ToString();
        var accept = Request.Headers.Accept.ToString();
        return string.Equals(requestedWith, "XMLHttpRequest", StringComparison.OrdinalIgnoreCase) ||
               accept.Contains("application/json", StringComparison.OrdinalIgnoreCase);
    }

    private static int MapFailureStatusCode(string error)
    {
        if (error.StartsWith("Unauthorized", StringComparison.OrdinalIgnoreCase))
        {
            return StatusCodes.Status403Forbidden;
        }
        if (error.Contains("not found", StringComparison.OrdinalIgnoreCase))
        {
            return StatusCodes.Status404NotFound;
        }
        return StatusCodes.Status400BadRequest;
    }

    private static string BuildCounterpartyLine(Complaint complaint, bool isStaff)
    {
        if (isStaff)
        {
            return $"Citizen: {complaint.CitizenFullName} ({complaint.CitizenEmail})";
        }

        var team = string.IsNullOrWhiteSpace(complaint.AssignedDepartmentName)
            ? "Verification Desk"
            : complaint.AssignedDepartmentName;
        return $"Case team: {team}";
    }

    private static string BuildScopeHint(UserRole? role) => role switch
    {
        UserRole.Citizen => "Start a case chat from one of your complaints or continue an existing conversation with the case team.",
        UserRole.VerificationOfficer => "Search any citizen by email, full name, complaint reference ID, or citizen account ID. Verification chat is available while a complaint is Submitted or Under Verification.",
        UserRole.DepartmentOfficer => "Search any citizen by email, full name, complaint reference ID, or citizen account ID. You can open chats for cases assigned to your department.",
        _ => "Search for a case to begin."
    };

    private static string BuildInitials(string? name, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return fallback;
        }

        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return fallback;
        }

        if (parts.Length == 1)
        {
            return parts[0].Length >= 2 ? parts[0][..2].ToUpperInvariant() : fallback;
        }

        return string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[^1][0]));
    }
}

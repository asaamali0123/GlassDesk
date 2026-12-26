using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Models.ViewModels;

public static class ChatDisplay
{
    public static string RoleLabel(UserRole role) => role switch
    {
        UserRole.Citizen => "Citizen",
        UserRole.VerificationOfficer => "Verification Officer",
        UserRole.DepartmentOfficer => "Department Officer",
        UserRole.Supervisor => "Supervisor",
        UserRole.Administrator => "Administrator",
        _ => role.ToString()
    };

    public static string StatusLabel(ComplaintStatus status) => status switch
    {
        ComplaintStatus.Submitted => "Submitted",
        ComplaintStatus.UnderVerification => "Under Verification",
        ComplaintStatus.AwaitingCitizenInformation => "Awaiting Citizen Information",
        ComplaintStatus.VerifiedAssigned => "Verified & Assigned",
        ComplaintStatus.AcknowledgmentPending => "Acknowledgment Pending",
        ComplaintStatus.InProgress => "In Progress",
        ComplaintStatus.Transferred => "Transferred",
        ComplaintStatus.AwaitingCitizenReview => "Awaiting Citizen Review",
        ComplaintStatus.Disputed => "Disputed",
        ComplaintStatus.ResolvedCitizenConfirmed => "Resolved (Citizen Confirmed)",
        ComplaintStatus.ClosedNoCitizenResponse => "Closed (No Citizen Response)",
        ComplaintStatus.ReopeningRequested => "Reopening Requested",
        ComplaintStatus.Reopened => "Reopened",
        ComplaintStatus.CancelledOrRejected => "Cancelled / Rejected",
        ComplaintStatus.ResolvedSupervisorUpheld => "Resolved (Supervisor Upheld)",
        _ => status.ToString()
    };

    public static string StatusBadgeClass(ComplaintStatus status) => status switch
    {
        ComplaintStatus.Submitted or ComplaintStatus.ClosedNoCitizenResponse => "badge-submitted",
        ComplaintStatus.UnderVerification or ComplaintStatus.AwaitingCitizenInformation
            or ComplaintStatus.AcknowledgmentPending or ComplaintStatus.InProgress
            or ComplaintStatus.AwaitingCitizenReview or ComplaintStatus.ReopeningRequested => "badge-verification",
        ComplaintStatus.VerifiedAssigned => "badge-assigned",
        ComplaintStatus.Transferred => "badge-transferred",
        ComplaintStatus.ResolvedCitizenConfirmed or ComplaintStatus.ResolvedSupervisorUpheld => "badge-resolved",
        ComplaintStatus.Disputed or ComplaintStatus.Reopened or ComplaintStatus.CancelledOrRejected => "badge-critical",
        _ => "badge-submitted"
    };

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }
        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:F1} KB";
        }
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }
}

public class ChatIndexViewModel
{
    public string? Query { get; set; }
    public bool IsStaff { get; set; }
    public bool HasSearched { get; set; }
    public string? SearchError { get; set; }
    public string RoleLabel { get; set; } = string.Empty;
    public string ScopeHint { get; set; } = string.Empty;
    public List<ChatConversationListItemViewModel> Conversations { get; set; } = new();
    public List<ChatCaseViewModel> SearchResults { get; set; } = new();
    public List<ChatCaseViewModel> StartableCases { get; set; } = new();
}

public class ChatConversationListItemViewModel
{
    public string ConversationId { get; set; } = string.Empty;
    public string PublicComplaintId { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string CitizenName { get; set; } = string.Empty;
    public string CitizenEmail { get; set; } = string.Empty;
    public string CounterpartyLine { get; set; } = string.Empty;
    public string? LastMessagePreview { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public int UnreadCount { get; set; }
    public ComplaintStatus Status { get; set; }
    public string StatusLabel { get; set; } = string.Empty;
    public string StatusBadgeClass { get; set; } = "badge-submitted";
    public string Initials { get; set; } = "GD";
}

public class ChatCaseViewModel
{
    public string ComplaintId { get; set; } = string.Empty;
    public string PublicComplaintId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string CitizenName { get; set; } = string.Empty;
    public string CitizenEmail { get; set; } = string.Empty;
    public string CitizenId { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string ApproximateArea { get; set; } = string.Empty;
    public string AssignedDepartmentName { get; set; } = string.Empty;
    public ComplaintStatus Status { get; set; }
    public string StatusLabel { get; set; } = string.Empty;
    public string StatusBadgeClass { get; set; } = "badge-submitted";
    public DateTime CreatedAtUtc { get; set; }
    public string? ConversationId { get; set; }
    public bool HasConversation => !string.IsNullOrWhiteSpace(ConversationId);
}

public class ChatConversationViewModel
{
    public string ConversationId { get; set; } = string.Empty;
    public string PublicComplaintId { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string CitizenName { get; set; } = string.Empty;
    public string CitizenEmail { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string ApproximateArea { get; set; } = string.Empty;
    public string AssignedDepartmentName { get; set; } = string.Empty;
    public ComplaintStatus Status { get; set; }
    public string StatusLabel { get; set; } = string.Empty;
    public string StatusBadgeClass { get; set; } = "badge-submitted";

    public string ViewerUserId { get; set; } = string.Empty;
    public string ViewerRoleLabel { get; set; } = string.Empty;
    public bool ViewerIsStaff { get; set; }
    public string CounterpartyLine { get; set; } = string.Empty;
    public string Initials { get; set; } = "GD";
    public string? CaseDetailsUrl { get; set; }

    public List<ChatMessageViewModel> Messages { get; set; } = new();

    public int MaxMessageLength { get; set; } = 2000;
    public int MaxFilesPerMessage { get; set; } = 5;
    public long MaxFileSizeBytes { get; set; } = 10 * 1024 * 1024;
    public long MaxFileSizeMb { get; set; } = 10;
    public string AllowedExtensionsLabel { get; set; } = ".jpg, .jpeg, .png, .webp, .pdf";
    public string SendUrl { get; set; } = string.Empty;
    public string MessagesUrl { get; set; } = string.Empty;
}

public class ChatMessageViewModel
{
    public string Id { get; set; } = string.Empty;
    public string SenderUserId { get; set; } = string.Empty;
    public string SenderName { get; set; } = string.Empty;
    public UserRole SenderRole { get; set; }
    public string SenderRoleLabel { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public string CreatedAtDisplay { get; set; } = string.Empty;
    public bool IsOwnMessage { get; set; }
    public List<ChatAttachmentViewModel> Attachments { get; set; } = new();
}

public class ChatAttachmentViewModel
{
    public string Id { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public string FormattedFileSize { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
}

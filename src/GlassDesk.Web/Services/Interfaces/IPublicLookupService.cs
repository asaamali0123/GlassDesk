using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Services.Interfaces;

public record PublicTimelineEntryDto(
    string ActionType,
    ComplaintStatus ToStatus,
    string PublicSummary,
    DateTime TimestampUtc
);

public record PublicComplaintLookupDto(
    string PublicComplaintId,
    string Title,
    string CategoryName,
    string ApproximateArea,
    ComplaintStatus Status,
    PriorityLevel? OfficialPriority,
    string? AssignedDepartmentName,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc,
    List<PublicTimelineEntryDto> Timeline
);

public interface IPublicLookupService
{
    Task<WorkflowResult<PublicComplaintLookupDto>> LookupByPublicIdAsync(string publicComplaintId, string? clientIp = null);
}

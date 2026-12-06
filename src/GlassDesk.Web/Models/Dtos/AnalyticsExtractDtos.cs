namespace GlassDesk.Web.Models.Dtos;

public record AnalyticsExtractRequest(
    int Page = 1,
    int PageSize = 100,
    DateTime? UpdatedSinceUtc = null,
    DateTime? SnapshotUpperBoundUtc = null,
    DateTime? AfterUpdatedAtUtc = null,
    DateTime? AfterCreatedAtUtc = null,
    string? AfterPublicComplaintId = null
);

public record AnalyticsExtractResponseDto(
    string SchemaVersion,
    DateTime ExtractedAtUtc,
    int Page,
    int PageSize,
    int TotalPages,
    int TotalComplaints,
    ActiveSlaPolicyExtractDto ActiveSlaPolicy,
    List<DepartmentExtractDto> Departments,
    List<CategoryExtractDto> Categories,
    List<AnonymizedComplaintExtractDto> Complaints,
    DateTime? SnapshotUpperBoundUtc = null,
    bool HasMore = false,
    DateTime? NextCursorUpdatedAtUtc = null,
    DateTime? NextCursorCreatedAtUtc = null,
    string? NextCursorPublicComplaintId = null,
    string ExtractionMode = "Full"
);

public record ActiveSlaPolicyExtractDto(
    int Version,
    int CriticalAckHours,
    int CriticalResolutionHours,
    int HighAckHours,
    int HighResolutionHours,
    int NormalAckHours,
    int NormalResolutionHours,
    int LowAckHours,
    int LowResolutionHours
);

public record DepartmentExtractDto(
    string Id,
    string Name,
    string Code
);

public record CategoryExtractDto(
    string Id,
    string Name,
    string DefaultDepartmentId
);

public record AnonymizedComplaintExtractDto(
    string PublicComplaintId,
    string CategoryId,
    string CategoryName,
    string? AssignedDepartmentId,
    string? AssignedDepartmentName,
    string ApproximateArea,
    int CitizenUrgency,
    int? OfficialPriority,
    int Status,
    int TransferCount,
    int ReopenCount,
    bool HasCitizenFeedback,
    int? CitizenRating,
    int CitizenEvidenceCount,
    int DepartmentOperationalEvidenceCount,
    int ResolutionEvidenceCount,
    DateTime CreatedAtUtc,
    DateTime? AssignedAtUtc,
    DateTime? AcknowledgedAtUtc,
    DateTime? ResolutionSubmittedAtUtc,
    DateTime? ReviewDeadlineUtc,
    DateTime? ClosedAtUtc,
    DateTime? DisputedAtUtc,
    DateTime? SupervisorDecisionAtUtc,
    DateTime? ReopenRequestedAtUtc,
    DateTime? ReopenedAtUtc,
    DateTime? UpdatedAtUtc,
    DateTime? AckSlaStartedAtUtc,
    DateTime? AckDeadlineUtc,
    bool? AckSlaMet,
    DateTime? ResolutionSlaStartedAtUtc,
    DateTime? ResolutionSlaDeadlineUtc,
    DateTime? ResolutionSlaStoppedAtUtc,
    bool? ResolutionSlaMet,
    int? SlaPolicyVersion,
    List<AnonymizedSlaPeriodDto> SlaPeriods,
    List<AnonymizedLifecycleEventDto> Events
);

public record AnonymizedSlaPeriodDto(
    string PeriodId,
    int CycleNumber,
    string PeriodType,
    string TriggerAction,
    string? DepartmentId,
    string? DepartmentName,
    int Priority,
    int TargetHours,
    int PolicyVersion,
    DateTime StartedAtUtc,
    DateTime DeadlineUtc,
    DateTime? CompletedAtUtc,
    string? Outcome,
    bool? MetSla,
    DateTime? OverdueFlaggedAtUtc
);

public record AnonymizedLifecycleEventDto(
    string ActionType,
    int ActorRole,
    int? FromStatus,
    int ToStatus,
    string? FromDepartmentId,
    string? FromDepartmentName,
    string? ToDepartmentId,
    string? ToDepartmentName,
    DateTime? PreviousAcknowledgedAtUtc,
    DateTime TimestampUtc
);
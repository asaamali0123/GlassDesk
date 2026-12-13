using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Domain.Entities;

public class SlaPeriodRecord
{
    public string PeriodId { get; set; } = string.Empty;
    public int CycleNumber { get; set; }
    public string PeriodType { get; set; } = string.Empty; // "Acknowledgment" or "Resolution"
    public string TriggerAction { get; set; } = string.Empty;

    public string? DepartmentId { get; set; }
    public string? DepartmentName { get; set; }
    public PriorityLevel Priority { get; set; }
    public int TargetHours { get; set; }
    public int PolicyVersion { get; set; }

    public DateTime StartedAtUtc { get; set; }
    public DateTime DeadlineUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }

    public string? Outcome { get; set; } // "Met", "Breached", "TransferredOnTime", "TransferredOverdue"
    public bool? MetSla { get; set; }
    public DateTime? OverdueFlaggedAtUtc { get; set; }
}

public class Complaint
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    // Unique random public ID (e.g., GD-20261031-7K9A)
    public string PublicComplaintId { get; set; } = string.Empty;

    public string CitizenId { get; set; } = string.Empty;
    public string CitizenFullName { get; set; } = string.Empty;
    public string CitizenEmail { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ApproximateArea { get; set; } = string.Empty;

    public string CategoryId { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;

    // Citizen input vs. official staff priority
    public UrgencyLevel CitizenUrgency { get; set; } = UrgencyLevel.Normal;
    public PriorityLevel? OfficialPriority { get; set; }
    public string? PriorityReason { get; set; }

    public ComplaintStatus Status { get; set; } = ComplaintStatus.Submitted;

    // Department routing
    public string? AssignedDepartmentId { get; set; }
    public string? AssignedDepartmentName { get; set; }
    public DateTime? AssignedAtUtc { get; set; }

    // Transfer tracking (Module 2)
    public int TransferCount { get; set; } = 0;
    public string? PreviousDepartmentId { get; set; }
    public string? PreviousDepartmentName { get; set; }
    public DateTime? TransferredAtUtc { get; set; }

    // SLA tracking (Phase 3 Module 1 — kept separate from 7-day citizen ReviewDeadlineUtc)
    public DateTime? AckSlaStartedAtUtc { get; set; }
    public DateTime? AckDeadlineUtc { get; set; }
    public bool? AckSlaMet { get; set; }

    public DateTime? ResolutionSlaStartedAtUtc { get; set; }
    public DateTime? ResolutionSlaDeadlineUtc { get; set; }
    public DateTime? ResolutionSlaStoppedAtUtc { get; set; }
    public bool? ResolutionSlaMet { get; set; }

    public int? SlaPolicyVersion { get; set; }
    public List<SlaPeriodRecord> SlaPeriods { get; set; } = new();

    // Resolution & 7-Day Citizen Review (Module 4)
    public string? ResolutionSummary { get; set; }
    public string? ResolvedByUserId { get; set; }
    public string? ResolvedByName { get; set; }
    public DateTime? ResolutionSubmittedAtUtc { get; set; }
    public DateTime? ReviewDeadlineUtc { get; set; }

    // Closure Tracking (Preserved safely for Reopen rejection rollback)
    public DateTime? ClosedAtUtc { get; set; }
    public string? ClosureReason { get; set; }
    public ComplaintStatus? PreviousClosedStatus { get; set; }

    // Dispute & Supervisor Decision
    public string? DisputeReason { get; set; }
    public DateTime? DisputedAtUtc { get; set; }
    public string? SupervisorDecisionReason { get; set; }
    public DateTime? SupervisorDecisionAtUtc { get; set; }
    public string? SupervisorActorId { get; set; }
    public string? SupervisorActorName { get; set; }

    // Reopening Tracking (Also stamps ReopenedAtUtc when dispute is upheld for rework)
    public int ReopenCount { get; set; } = 0;
    public string? ReopenReason { get; set; }
    public DateTime? ReopenRequestedAtUtc { get; set; }
    public DateTime? ReopenedAtUtc { get; set; }

    // Citizen Feedback flag (individual rating/comment stored privately in complaintFeedback)
    public bool HasCitizenFeedback { get; set; } = false;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAtUtc { get; set; }
    public DateTime? AcknowledgedAtUtc { get; set; }
}
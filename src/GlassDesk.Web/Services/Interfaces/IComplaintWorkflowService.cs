using System.Security.Claims;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Services.Interfaces;

public class WorkflowResult<T>
{
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public T? Value { get; set; }

    public static WorkflowResult<T> Ok(T value) => new() { Success = true, Value = value };
    public static WorkflowResult<T> Fail(string error) => new() { Success = false, ErrorMessage = error };
}

public record SubmitComplaintInput(
    string Title,
    string Description,
    string ApproximateArea,
    string CategoryId,
    UrgencyLevel CitizenUrgency
);

public record VerifyAndAssignInput(
    string ComplaintId,
    string AssignedDepartmentId,
    PriorityLevel OfficialPriority,
    string PriorityReason
);

public record AcknowledgeComplaintInput(
    string ComplaintId,
    string? Notes = null
);

public record AddProgressUpdateInput(
    string ComplaintId,
    string PublicSummary,
    string? InternalNotes = null
);

public record TransferComplaintInput(
    string ComplaintId,
    string DestinationDepartmentId,
    string TransferReason,
    string? InternalHandoffNotes = null
);

public interface IComplaintWorkflowService
{
    /// <summary>
    /// Processes citizen intake, generates collision-safe public reference ID, 
    /// initializes state to Submitted, and persists initial timeline event.
    /// </summary>
    Task<WorkflowResult<Complaint>> SubmitComplaintAsync(SubmitComplaintInput input, ClaimsPrincipal citizenUser);

    /// <summary>
    /// Validates verification preconditions, transitions state to VerifiedAssigned, 
    /// assigns official priority/reason, and appends the timeline action.
    /// </summary>
    Task<WorkflowResult<Complaint>> VerifyAndAssignAsync(VerifyAndAssignInput input, ClaimsPrincipal verifierUser);

    /// <summary>
    /// Acknowledges a verified or transferred complaint by an authorized Department Officer,
    /// transitioning status from VerifiedAssigned or Transferred to InProgress, and recording AcknowledgedAtUtc.
    /// </summary>
    Task<WorkflowResult<Complaint>> AcknowledgeComplaintAsync(AcknowledgeComplaintInput input, ClaimsPrincipal officerUser);

    /// <summary>
    /// Adds an operational progress update to an InProgress complaint assigned to the officer's department,
    /// appending a timeline action while preserving the InProgress status.
    /// </summary>
    Task<WorkflowResult<Complaint>> AddProgressUpdateAsync(AddProgressUpdateInput input, ClaimsPrincipal officerUser);

    /// <summary>
    /// Transfers a complaint in VerifiedAssigned or InProgress status from the owning Department Officer's
    /// department to another active municipal department, resetting AcknowledgedAtUtc, recording immutable
    /// transfer history, and dispatching in-app notifications.
    /// </summary>
    Task<WorkflowResult<Complaint>> TransferComplaintAsync(TransferComplaintInput input, ClaimsPrincipal officerUser);
}
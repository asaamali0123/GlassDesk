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

public record SubmitResolutionInput(
    string ComplaintId,
    string ResolutionSummary,
    string? InternalNotes = null
);

public record AcceptResolutionInput(
    string ComplaintId,
    string? Note = null
);

public record DisputeResolutionInput(
    string ComplaintId,
    string DisputeReason
);

public record ReviewDisputeInput(
    string ComplaintId,
    bool ApproveDispute,
    string DecisionReason
);

public record RequestReopeningInput(
    string ComplaintId,
    string ReopenReason
);

public record ReviewReopeningInput(
    string ComplaintId,
    bool ApproveReopening,
    string DecisionReason
);

public record SubmitFeedbackInput(
    string ComplaintId,
    int Rating,
    string? Comment = null
);

public record PublicDashboardStats(
    int TotalComplaints,
    int ResolvedComplaints,
    int TotalFeedbackResponses,
    double AverageRating,
    int PositiveRatingCount
);

public interface IComplaintWorkflowService
{
    Task<WorkflowResult<Complaint>> SubmitComplaintAsync(SubmitComplaintInput input, ClaimsPrincipal citizenUser);
    Task<WorkflowResult<Complaint>> VerifyAndAssignAsync(VerifyAndAssignInput input, ClaimsPrincipal verifierUser);
    Task<WorkflowResult<Complaint>> AcknowledgeComplaintAsync(AcknowledgeComplaintInput input, ClaimsPrincipal officerUser);
    Task<WorkflowResult<Complaint>> AddProgressUpdateAsync(AddProgressUpdateInput input, ClaimsPrincipal officerUser);
    Task<WorkflowResult<Complaint>> TransferComplaintAsync(TransferComplaintInput input, ClaimsPrincipal officerUser);

    /// <summary>
    /// Transitions an InProgress complaint to AwaitingCitizenReview with a 7-calendar-day deadline
    /// after verifying mandatory fresh ResolutionEvidence via IEvidenceService.
    /// </summary>
    Task<WorkflowResult<Complaint>> SubmitResolutionAsync(SubmitResolutionInput input, ClaimsPrincipal officerUser);

    /// <summary>
    /// Transitions an AwaitingCitizenReview complaint to ResolvedCitizenConfirmed by the owning Citizen.
    /// </summary>
    Task<WorkflowResult<Complaint>> AcceptResolutionAsync(AcceptResolutionInput input, ClaimsPrincipal citizenUser);

    /// <summary>
    /// Transitions an AwaitingCitizenReview complaint to Disputed by the owning Citizen with a mandatory reason.
    /// </summary>
    Task<WorkflowResult<Complaint>> DisputeResolutionAsync(DisputeResolutionInput input, ClaimsPrincipal citizenUser);

    /// <summary>
    /// Closes any AwaitingCitizenReview complaints whose 7-calendar-day review deadline has elapsed,
    /// transitioning them atomically to ClosedNoCitizenResponse.
    /// </summary>
    Task<int> ProcessExpiredReviewsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Allows a Supervisor to approve (Disputed -> Reopened) or reject (Disputed -> ResolvedSupervisorUpheld)
    /// a citizen dispute with a mandatory decision reason.
    /// </summary>
    Task<WorkflowResult<Complaint>> ReviewDisputeAsync(ReviewDisputeInput input, ClaimsPrincipal supervisorUser);

    /// <summary>
    /// Allows the owning Citizen to request reopening from ResolvedCitizenConfirmed,
    /// ClosedNoCitizenResponse, or ResolvedSupervisorUpheld.
    /// </summary>
    Task<WorkflowResult<Complaint>> RequestReopeningAsync(RequestReopeningInput input, ClaimsPrincipal citizenUser);

    /// <summary>
    /// Allows a Supervisor to approve (ReopeningRequested -> Reopened) or reject
    /// (ReopeningRequested -> PreviousClosedStatus) a reopening request with a mandatory reason.
    /// </summary>
    Task<WorkflowResult<Complaint>> ReviewReopeningAsync(ReviewReopeningInput input, ClaimsPrincipal supervisorUser);

    /// <summary>
    /// Records optional 1-5 star private citizen feedback once after closure.
    /// </summary>
    Task<WorkflowResult<ComplaintFeedback>> SubmitFeedbackAsync(SubmitFeedbackInput input, ClaimsPrincipal citizenUser);

    /// <summary>
    /// Returns strictly privacy-safe aggregate public dashboard statistics (no individual comments or identities).
    /// </summary>
    Task<PublicDashboardStats> GetPublicDashboardStatsAsync();
}
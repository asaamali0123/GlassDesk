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

public record RejectTransferInput(
    string ComplaintId,
    string RejectionReason,
    string? InternalNotes = null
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
    /// Allows the receiving department to reject and return a misrouted transfer back to the originating department with a reason.
    /// </summary>
    Task<WorkflowResult<Complaint>> RejectTransferAsync(RejectTransferInput input, ClaimsPrincipal officerUser);

    Task<WorkflowResult<Complaint>> SubmitResolutionAsync(SubmitResolutionInput input, ClaimsPrincipal officerUser);
    Task<WorkflowResult<Complaint>> AcceptResolutionAsync(AcceptResolutionInput input, ClaimsPrincipal citizenUser);
    Task<WorkflowResult<Complaint>> DisputeResolutionAsync(DisputeResolutionInput input, ClaimsPrincipal citizenUser);
    Task<int> ProcessExpiredReviewsAsync(CancellationToken cancellationToken = default);
    Task<WorkflowResult<Complaint>> ReviewDisputeAsync(ReviewDisputeInput input, ClaimsPrincipal supervisorUser);
    Task<WorkflowResult<Complaint>> RequestReopeningAsync(RequestReopeningInput input, ClaimsPrincipal citizenUser);
    Task<WorkflowResult<Complaint>> ReviewReopeningAsync(ReviewReopeningInput input, ClaimsPrincipal supervisorUser);
    Task<WorkflowResult<ComplaintFeedback>> SubmitFeedbackAsync(SubmitFeedbackInput input, ClaimsPrincipal citizenUser);
    Task<PublicDashboardStats> GetPublicDashboardStatsAsync();
}
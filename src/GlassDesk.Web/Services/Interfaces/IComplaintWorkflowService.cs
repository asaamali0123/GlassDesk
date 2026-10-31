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
}
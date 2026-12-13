using System.Security.Claims;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Services.Interfaces;

public record UpdateSlaSettingsInput(
    int CriticalAckHours,
    int CriticalResolutionHours,
    int HighAckHours,
    int HighResolutionHours,
    int NormalAckHours,
    int NormalResolutionHours,
    int LowAckHours,
    int LowResolutionHours
);

public interface ISlaService
{
    Task<SlaSettings> GetActivePolicyAsync();
    Task<WorkflowResult<SlaSettings>> UpdatePolicyAsync(UpdateSlaSettingsInput input, ClaimsPrincipal adminUser);

    (DateTime AckDeadlineUtc, DateTime ResolutionDeadlineUtc, List<SlaPeriodRecord> Periods) BuildInitialAssignmentSla(
        string departmentId,
        string departmentName,
        PriorityLevel priority,
        SlaSettings policy,
        DateTime assignedAtUtc);

    (List<SlaPeriodRecord> UpdatedPeriods, bool AckMet) CloseActiveAcknowledgmentPeriod(
        IEnumerable<SlaPeriodRecord>? existingPeriods,
        DateTime acknowledgedAtUtc);

    (List<SlaPeriodRecord> UpdatedPeriods, DateTime NewAckDeadlineUtc) ApplyTransferAcknowledgmentReset(
        IEnumerable<SlaPeriodRecord>? existingPeriods,
        string destinationDepartmentId,
        string destinationDepartmentName,
        PriorityLevel priority,
        SlaSettings policy,
        DateTime transferredAtUtc);

    (List<SlaPeriodRecord> UpdatedPeriods, bool ResolutionMet) CloseActiveResolutionPeriod(
        IEnumerable<SlaPeriodRecord>? existingPeriods,
        DateTime resolutionSubmittedAtUtc);

    (List<SlaPeriodRecord> UpdatedPeriods, DateTime NewAckDeadlineUtc, DateTime NewResolutionDeadlineUtc) ApplyReopenSlaReset(
        IEnumerable<SlaPeriodRecord>? existingPeriods,
        string? departmentId,
        string? departmentName,
        PriorityLevel priority,
        SlaSettings policy,
        DateTime reopenedAtUtc,
        string triggerAction);

    bool IsAckOverdue(Complaint complaint, DateTime utcNow);
    bool IsResolutionOverdue(Complaint complaint, DateTime utcNow);

    Task<int> ProcessOverdueSlasAsync(CancellationToken cancellationToken = default);
}
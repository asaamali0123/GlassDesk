using System.Security.Claims;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Interfaces;

namespace GlassDesk.Web.Services.Implementations;

public static class PredictiveDelayRiskUiHelper
{
    private static readonly HashSet<ComplaintStatus> ActiveStatuses = new()
    {
        ComplaintStatus.VerifiedAssigned,
        ComplaintStatus.Transferred,
        ComplaintStatus.InProgress,
        ComplaintStatus.Reopened
    };

    public static async Task<ComplaintDelayRiskCardViewModel?> BuildDelayRiskCardAsync(
        IPredictiveAnalyticsService? predictiveService,
        Complaint complaint,
        IEnumerable<EvidenceItemViewModel> visibleEvidence,
        ClaimsPrincipal? user,
        CancellationToken cancellationToken = default)
    {
        if (predictiveService == null)
        {
            return null;
        }

        if (!ActiveStatuses.Contains(complaint.Status))
        {
            return new ComplaintDelayRiskCardViewModel
            {
                IsEligibleForEvaluation = false,
                IneligibleReason = $"Advisory delay-risk scoring applies only to active assigned complaints (current status: {complaint.Status})."
            };
        }

        var citizenEvidenceCount = visibleEvidence.Count(e =>
            e.EvidenceType == EvidenceType.CitizenInitial ||
            e.EvidenceType == EvidenceType.CitizenFollowUp);

        var result = await predictiveService.GetComplaintDelayRiskAsync(
            complaint,
            citizenEvidenceCount,
            requestedDataset: "real",
            user: user,
            cancellationToken: cancellationToken);

        if (result.Success && result.Value != null)
        {
            return new ComplaintDelayRiskCardViewModel
            {
                IsEligibleForEvaluation = true,
                Prediction = result.Value
            };
        }

        var err = result.ErrorMessage ?? "Advisory delay-risk evaluation unavailable.";
        var isOffline = err.Contains("Service Unavailable", StringComparison.OrdinalIgnoreCase) ||
                        err.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
                        err.Contains("offline", StringComparison.OrdinalIgnoreCase) ||
                        err.Contains("unreachable", StringComparison.OrdinalIgnoreCase);

        return new ComplaintDelayRiskCardViewModel
        {
            IsEligibleForEvaluation = true,
            ErrorMessage = err,
            IsServiceOffline = isOffline
        };
    }
}

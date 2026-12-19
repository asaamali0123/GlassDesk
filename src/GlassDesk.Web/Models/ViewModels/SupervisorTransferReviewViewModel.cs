using System.ComponentModel.DataAnnotations;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Services.Dsa;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace GlassDesk.Web.Models.ViewModels;

public class SupervisorTransferReviewViewModel
{
    public string? SelectedDepartmentId { get; set; }
    public List<SelectListItem> DepartmentOptions { get; set; } = new();

    public int TotalTransferEvents { get; set; }
    public int DistinctComplaintsTransferred { get; set; }
    public int CurrentlyAwaitingAcknowledgment { get; set; }
    public int MultiTransferComplaintsCount { get; set; }

    public List<TransferRoutePatternRow> RoutingPatterns { get; set; } = new();
    public List<DepartmentTransferSummaryRow> DepartmentFlows { get; set; } = new();
    public List<TransferAuditLogRow> RecentTransfers { get; set; } = new();

    // DSA Component E: Directed Transfer Graph + DFS Cycle Detection + BFS Reachability
    public TransferGraphInsightsViewModel TransferGraph { get; set; } = new();
}

public class TransferGraphInsightsViewModel
{
    public int VertexCount { get; set; }
    public int DirectedEdgeCount { get; set; }
    public List<RoutingCycleResult> DetectedCycles { get; set; } = new();
    public List<PingPongComplaintResult> PingPongComplaints { get; set; } = new();
    public string BfsSourceDepartmentName { get; set; } = string.Empty;
    public List<BfsReachabilityRow> BfsReachableDepartments { get; set; } = new();
}

public class TransferRoutePatternRow
{
    public string FromDepartmentName { get; set; } = string.Empty;
    public string ToDepartmentName { get; set; } = string.Empty;
    public int TransferCount { get; set; }
    public DateTime LastTransferredAtUtc { get; set; }
}

public class DepartmentTransferSummaryRow
{
    public string DepartmentId { get; set; } = string.Empty;
    public string DepartmentName { get; set; } = string.Empty;
    public string DepartmentCode { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public int OutboundTransfers { get; set; }
    public int InboundTransfers { get; set; }
    public int PendingAcknowledgmentCount { get; set; }
}

public class TransferAuditLogRow
{
    public string ComplaintId { get; set; } = string.Empty;
    public string PublicComplaintId { get; set; } = string.Empty;
    public string FromDepartmentName { get; set; } = string.Empty;
    public string ToDepartmentName { get; set; } = string.Empty;
    public string InitiatingOfficerName { get; set; } = string.Empty;
    public string TransferReason { get; set; } = string.Empty;
    public ComplaintStatus? FromStatus { get; set; }
    public ComplaintStatus ToStatus { get; set; }
    public DateTime TimestampUtc { get; set; }
}

public class SupervisorComplaintAuditViewModel
{
    public Complaint Complaint { get; set; } = new();
    public List<ComplaintAction> Timeline { get; set; } = new();
    public List<EvidenceItemViewModel> EvidenceItems { get; set; } = new();
    public bool IsAckOverdue { get; set; }
    public bool IsResolutionOverdue { get; set; }
    public ComplaintDelayRiskCardViewModel? DelayRiskCard { get; set; }
}

public class SupervisorReviewQueueViewModel
{
    public List<Complaint> DisputedComplaints { get; set; } = new();
    public List<Complaint> ReopeningRequests { get; set; } = new();
    public List<Complaint> OverdueComplaints { get; set; } = new();
    public List<Complaint> RecentReviewedDecisions { get; set; } = new();
}

public class SupervisorDecisionInputViewModel
{
    [Required(ErrorMessage = "Complaint identifier is required")]
    public string ComplaintId { get; set; } = string.Empty;

    public bool Approve { get; set; }

    [Required(ErrorMessage = "A supervisory decision reason is required")]
    [StringLength(1500, MinimumLength = 10, ErrorMessage = "Decision reason must be between 10 and 1500 characters")]
    public string DecisionReason { get; set; } = string.Empty;
}
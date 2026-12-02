using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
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
}
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Dsa;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Controllers;

[Authorize(Roles = "Supervisor")]
public class SupervisorController : Controller
{
    private readonly GlassDeskDbContext _context;
    private readonly IEvidenceService? _evidenceService;
    private readonly IComplaintWorkflowService? _workflowService;
    private readonly ISlaService? _slaService;
    private readonly IPredictiveAnalyticsService? _predictiveService;
    private readonly TimeProvider _timeProvider;

    public SupervisorController(
        GlassDeskDbContext context,
        IEvidenceService? evidenceService = null,
        IComplaintWorkflowService? workflowService = null,
        ISlaService? slaService = null,
        TimeProvider? timeProvider = null,
        IPredictiveAnalyticsService? predictiveService = null)
    {
        _context = context;
        _evidenceService = evidenceService;
        _workflowService = workflowService;
        _slaService = slaService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _predictiveService = predictiveService;
    }

    [HttpGet]
    public async Task<IActionResult> Transfers(string? departmentId = null)
    {
        var transferActions = await _context.ComplaintActions
            .Find(a => a.ActionType == "Department Transfer" || a.ActionType == "Transfer Rejected & Returned")
            .SortByDescending(a => a.TimestampUtc)
            .ToListAsync();

        var departments = await _context.Departments
            .Find(_ => true)
            .SortBy(d => d.Name)
            .ToListAsync();

        var transferredComplaints = await _context.Complaints
            .Find(c => c.TransferCount > 0)
            .ToListAsync();

        var routingPatterns = transferActions
            .GroupBy(a => new
            {
                FromName = string.IsNullOrWhiteSpace(a.FromDepartmentName) ? "Unknown Department" : a.FromDepartmentName,
                ToName = string.IsNullOrWhiteSpace(a.ToDepartmentName) ? "Unknown Department" : a.ToDepartmentName
            })
            .Select(g => new TransferRoutePatternRow
            {
                FromDepartmentName = g.Key.FromName,
                ToDepartmentName = g.Key.ToName,
                TransferCount = g.Count(),
                LastTransferredAtUtc = g.Max(x => x.TimestampUtc)
            })
            .OrderByDescending(r => r.TransferCount)
            .ThenByDescending(r => r.LastTransferredAtUtc)
            .ToList();

        var departmentFlows = departments.Select(d => new DepartmentTransferSummaryRow
        {
            DepartmentId = d.Id,
            DepartmentName = d.Name,
            DepartmentCode = d.Code,
            IsActive = d.IsActive,
            OutboundTransfers = transferActions.Count(a => a.FromDepartmentId == d.Id),
            InboundTransfers = transferActions.Count(a => a.ToDepartmentId == d.Id),
            PendingAcknowledgmentCount = transferredComplaints.Count(c =>
                c.AssignedDepartmentId == d.Id && c.Status == ComplaintStatus.Transferred)
        })
        .Where(row => row.OutboundTransfers > 0 || row.InboundTransfers > 0 || row.PendingAcknowledgmentCount > 0)
        .OrderByDescending(row => row.OutboundTransfers + row.InboundTransfers)
        .ThenBy(row => row.DepartmentName)
        .ToList();

        // DSA Component E: Directed Transfer Graph + DFS Cycle Detection + BFS Reachability
        var graph = DepartmentTransferGraph.BuildFromActions(departments, transferActions);
        var detectedCycles = graph.DetectRoutingCycles();
        var pingPongComplaints = graph.GetPingPongComplaints().ToList();
        var bfsSourceId = !string.IsNullOrWhiteSpace(departmentId)
            ? departmentId
            : graph.GetHighestTrafficDepartmentId();
        var bfsSourceName = departments.FirstOrDefault(d => d.Id == bfsSourceId)?.Name ?? "Selected Department";
        var bfsReachable = graph.FindReachableDepartmentsBfs(bfsSourceId);

        var filteredActions = string.IsNullOrWhiteSpace(departmentId)
            ? transferActions
            : transferActions.Where(a => a.FromDepartmentId == departmentId || a.ToDepartmentId == departmentId).ToList();

        var recentTransfers = filteredActions.Select(a => new TransferAuditLogRow
        {
            ComplaintId = a.ComplaintId,
            PublicComplaintId = a.PublicComplaintId,
            FromDepartmentName = string.IsNullOrWhiteSpace(a.FromDepartmentName) ? "Unknown" : a.FromDepartmentName,
            ToDepartmentName = string.IsNullOrWhiteSpace(a.ToDepartmentName) ? "Unknown" : a.ToDepartmentName,
            InitiatingOfficerName = string.IsNullOrWhiteSpace(a.ActorName) ? "Department Officer" : a.ActorName,
            TransferReason = string.IsNullOrWhiteSpace(a.Reason) ? a.PublicSummary : a.Reason,
            FromStatus = a.FromStatus,
            ToStatus = a.ToStatus,
            TimestampUtc = a.TimestampUtc
        }).ToList();

        var viewModel = new SupervisorTransferReviewViewModel
        {
            SelectedDepartmentId = departmentId,
            DepartmentOptions = departments.Select(d => new SelectListItem
            {
                Value = d.Id,
                Text = $"{d.Name} ({d.Code})",
                Selected = d.Id == departmentId
            }).ToList(),
            TotalTransferEvents = transferActions.Count,
            DistinctComplaintsTransferred = transferredComplaints.Count,
            CurrentlyAwaitingAcknowledgment = transferredComplaints.Count(c => c.Status == ComplaintStatus.Transferred),
            MultiTransferComplaintsCount = transferredComplaints.Count(c => c.TransferCount > 1),
            RoutingPatterns = routingPatterns,
            DepartmentFlows = departmentFlows,
            RecentTransfers = recentTransfers,
            TransferGraph = new TransferGraphInsightsViewModel
            {
                VertexCount = graph.VertexCount,
                DirectedEdgeCount = graph.EdgeCount,
                DetectedCycles = detectedCycles,
                PingPongComplaints = pingPongComplaints,
                BfsSourceDepartmentName = bfsSourceName,
                BfsReachableDepartments = bfsReachable
            }
        };

        return View(viewModel);
    }

    [HttpGet]
    public async Task<IActionResult> Reviews()
    {
        var disputed = await _context.Complaints
            .Find(c => c.Status == ComplaintStatus.Disputed)
            .SortBy(c => c.DisputedAtUtc)
            .ToListAsync();

        var reopeningRequests = await _context.Complaints
            .Find(c => c.Status == ComplaintStatus.ReopeningRequested)
            .SortBy(c => c.ReopenRequestedAtUtc)
            .ToListAsync();

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var activeComplaints = await _context.Complaints
            .Find(c => c.Status == ComplaintStatus.VerifiedAssigned ||
                       c.Status == ComplaintStatus.Transferred ||
                       c.Status == ComplaintStatus.Reopened ||
                       c.Status == ComplaintStatus.InProgress)
            .SortByDescending(c => c.OfficialPriority)
            .ThenBy(c => c.CreatedAtUtc)
            .ToListAsync();

        var overdueComplaints = activeComplaints
            .Where(c => (_slaService?.IsAckOverdue(c, now) ?? false) || (_slaService?.IsResolutionOverdue(c, now) ?? false))
            .ToList();

        var recentDecisions = await _context.Complaints
            .Find(c => c.SupervisorDecisionAtUtc != null)
            .SortByDescending(c => c.SupervisorDecisionAtUtc)
            .Limit(20)
            .ToListAsync();

        var viewModel = new SupervisorReviewQueueViewModel
        {
            DisputedComplaints = disputed,
            ReopeningRequests = reopeningRequests,
            OverdueComplaints = overdueComplaints,
            RecentReviewedDecisions = recentDecisions
        };

        return View(viewModel);
    }

    [HttpGet]
    public async Task<IActionResult> Details(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            TempData["ErrorMessage"] = "Complaint identifier is required.";
            return RedirectToAction(nameof(Transfers));
        }

        var complaint = await FindComplaintSafelyAsync(id);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint was not found.";
            return RedirectToAction(nameof(Transfers));
        }

        var timeline = await _context.ComplaintActions
            .Find(a => a.ComplaintId == complaint.Id)
            .SortBy(a => a.TimestampUtc)
            .ToListAsync();

        var evidenceItems = new List<EvidenceItemViewModel>();
        if (_evidenceService != null)
        {
            var evidenceResult = await _evidenceService.GetVisibleEvidenceForComplaintAsync(complaint.Id, User);
            if (evidenceResult.Success && evidenceResult.Value != null)
            {
                evidenceItems = evidenceResult.Value
                    .Select(e => EvidenceItemViewModel.FromEntity(e, includeStaffAttribution: true))
                    .ToList();
            }
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var delayRiskCard = await PredictiveDelayRiskUiHelper.BuildDelayRiskCardAsync(
            _predictiveService,
            complaint,
            evidenceItems,
            User);

        var viewModel = new SupervisorComplaintAuditViewModel
        {
            Complaint = complaint,
            Timeline = timeline,
            EvidenceItems = evidenceItems,
            IsAckOverdue = _slaService?.IsAckOverdue(complaint, now) ?? false,
            IsResolutionOverdue = _slaService?.IsResolutionOverdue(complaint, now) ?? false,
            DelayRiskCard = delayRiskCard
        };

        return View(viewModel);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DecideDispute(SupervisorDecisionInputViewModel model)
    {
        if (_workflowService == null)
        {
            TempData["ErrorMessage"] = "Workflow service unavailable.";
            return RedirectToAction(nameof(Reviews));
        }

        var complaint = await FindComplaintSafelyAsync(model.ComplaintId);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint was not found.";
            return RedirectToAction(nameof(Reviews));
        }

        if (!ModelState.IsValid)
        {
            var errMsg = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
            TempData["ErrorMessage"] = string.IsNullOrWhiteSpace(errMsg) ? "Please provide a valid decision reason (minimum 10 characters)." : errMsg;
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        var result = await _workflowService.ReviewDisputeAsync(
            new ReviewDisputeInput(complaint.Id, model.Approve, model.DecisionReason),
            User);

        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Could not record dispute decision.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        TempData["SuccessMessage"] = model.Approve
            ? $"Dispute approved for {complaint.PublicComplaintId}. Complaint returned to {complaint.AssignedDepartmentName ?? "department"} as Reopened."
            : $"Dispute rejected for {complaint.PublicComplaintId}. Complaint closed as ResolvedSupervisorUpheld.";
        return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DecideReopening(SupervisorDecisionInputViewModel model)
    {
        if (_workflowService == null)
        {
            TempData["ErrorMessage"] = "Workflow service unavailable.";
            return RedirectToAction(nameof(Reviews));
        }

        var complaint = await FindComplaintSafelyAsync(model.ComplaintId);
        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint was not found.";
            return RedirectToAction(nameof(Reviews));
        }

        if (!ModelState.IsValid)
        {
            var errMsg = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
            TempData["ErrorMessage"] = string.IsNullOrWhiteSpace(errMsg) ? "Please provide a valid decision reason (minimum 10 characters)." : errMsg;
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        var result = await _workflowService.ReviewReopeningAsync(
            new ReviewReopeningInput(complaint.Id, model.Approve, model.DecisionReason),
            User);

        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? "Could not record reopening decision.";
            return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
        }

        TempData["SuccessMessage"] = model.Approve
            ? $"Reopening approved for {complaint.PublicComplaintId}. Department must acknowledge Reopened complaint before work resumes."
            : $"Reopening rejected for {complaint.PublicComplaintId}. Restored to {result.Value!.Status}.";
        return RedirectToAction(nameof(Details), new { id = complaint.PublicComplaintId });
    }

    private async Task<Complaint?> FindComplaintSafelyAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var complaint = await _context.Complaints
            .Find(c => c.PublicComplaintId == id)
            .FirstOrDefaultAsync();

        if (complaint == null && ObjectId.TryParse(id, out _))
        {
            complaint = await _context.Complaints
                .Find(c => c.Id == id)
                .FirstOrDefaultAsync();
        }

        return complaint;
    }
}
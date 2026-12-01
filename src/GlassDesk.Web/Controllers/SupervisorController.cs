using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.ViewModels;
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

    public SupervisorController(GlassDeskDbContext context)
    {
        _context = context;
    }

    [HttpGet]
    public async Task<IActionResult> Transfers(string? departmentId = null)
    {
        var transferActions = await _context.ComplaintActions
            .Find(a => a.ActionType == "Department Transfer")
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
            TransferReason = a.Reason,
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
            RecentTransfers = recentTransfers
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

        // Route hardening: query PublicComplaintId first, ObjectId fallback
        var complaint = await _context.Complaints
            .Find(c => c.PublicComplaintId == id)
            .FirstOrDefaultAsync();

        if (complaint == null && ObjectId.TryParse(id, out _))
        {
            complaint = await _context.Complaints
                .Find(c => c.Id == id)
                .FirstOrDefaultAsync();
        }

        if (complaint == null)
        {
            TempData["ErrorMessage"] = "Complaint was not found.";
            return RedirectToAction(nameof(Transfers));
        }

        var timeline = await _context.ComplaintActions
            .Find(a => a.ComplaintId == complaint.Id)
            .SortBy(a => a.TimestampUtc)
            .ToListAsync();

        var viewModel = new SupervisorComplaintAuditViewModel
        {
            Complaint = complaint,
            Timeline = timeline
        };

        return View(viewModel);
    }
}
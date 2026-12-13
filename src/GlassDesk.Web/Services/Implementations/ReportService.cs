using System.Security.Claims;
using System.Text;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Services.Interfaces;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Services.Implementations;

public class ReportService : IReportService
{
    private readonly GlassDeskDbContext _context;
    private readonly ISlaService _slaService;
    private readonly TimeProvider _timeProvider;

    private static readonly char[] FormulaTriggerChars = { '=', '+', '-', '@', '\t', '\r' };

    public ReportService(
        GlassDeskDbContext context,
        ISlaService slaService,
        TimeProvider? timeProvider = null)
    {
        _context = context;
        _slaService = slaService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<WorkflowResult<OperationalReportDto>> GenerateOperationalReportAsync(
        ReportFilterInput filter,
        ClaimsPrincipal user)
    {
        var scope = ResolveAuthorizationScope(filter, user);
        if (!scope.Success)
        {
            return WorkflowResult<OperationalReportDto>.Fail(scope.ErrorMessage!);
        }

        if (filter.FromDateUtc.HasValue && filter.ToDateUtc.HasValue &&
            filter.FromDateUtc.Value > filter.ToDateUtc.Value)
        {
            return WorkflowResult<OperationalReportDto>.Fail(
                "Validation error: Start date cannot be later than end date.");
        }

        var (isCrossDept, effectiveDeptId) = scope.Value;

        var filters = new List<FilterDefinition<Complaint>>();
        if (!string.IsNullOrWhiteSpace(effectiveDeptId))
        {
            filters.Add(Builders<Complaint>.Filter.Eq(c => c.AssignedDepartmentId, effectiveDeptId));
        }

        if (filter.FromDateUtc.HasValue)
        {
            filters.Add(Builders<Complaint>.Filter.Gte(c => c.CreatedAtUtc, filter.FromDateUtc.Value));
        }

        if (filter.ToDateUtc.HasValue)
        {
            // Inclusive end-of-day when midnight date is supplied
            var inclusiveEnd = filter.ToDateUtc.Value.TimeOfDay == TimeSpan.Zero
                ? filter.ToDateUtc.Value.Date.AddDays(1).AddTicks(-1)
                : filter.ToDateUtc.Value;
            filters.Add(Builders<Complaint>.Filter.Lte(c => c.CreatedAtUtc, inclusiveEnd));
        }

        var mongoFilter = filters.Count > 0
            ? Builders<Complaint>.Filter.And(filters)
            : Builders<Complaint>.Filter.Empty;

        // Project ONLY non-PII operational fields
        var complaints = await _context.Complaints
            .Find(mongoFilter)
            .ToListAsync();

        var departments = await _context.Departments
            .Find(_ => true)
            .SortBy(d => d.Name)
            .ToListAsync();

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var scopeLabel = "All Municipal Departments";
        if (!string.IsNullOrWhiteSpace(effectiveDeptId))
        {
            var matchedDept = departments.FirstOrDefault(d => d.Id == effectiveDeptId);
            scopeLabel = matchedDept?.Name ?? user.FindFirstValue("DepartmentName") ?? "Assigned Department";
        }

        var countsByStatus = Enum.GetValues<ComplaintStatus>()
            .Select(s => new ReportCountRow(s.ToString(), complaints.Count(c => c.Status == s)))
            .Where(r => r.Count > 0)
            .ToList();

        var countsByPriority = Enum.GetValues<PriorityLevel>()
            .OrderByDescending(p => (int)p)
            .Select(p => new ReportCountRow(p.ToString(), complaints.Count(c => c.OfficialPriority == p)))
            .ToList();

        var unassignedPriorityCount = complaints.Count(c => !c.OfficialPriority.HasValue);
        if (unassignedPriorityCount > 0)
        {
            countsByPriority.Add(new ReportCountRow("Unassigned (Pending Verification)", unassignedPriorityCount));
        }

        var deptRows = new List<DepartmentReportRow>();
        var targetDepartments = !string.IsNullOrWhiteSpace(effectiveDeptId)
            ? departments.Where(d => d.Id == effectiveDeptId).ToList()
            : departments;

        foreach (var d in targetDepartments)
        {
            var deptCases = complaints.Where(c => c.AssignedDepartmentId == d.Id).ToList();
            deptRows.Add(new DepartmentReportRow(
                DepartmentId: d.Id,
                DepartmentName: d.Name,
                DepartmentCode: d.Code,
                TotalAssigned: deptCases.Count,
                ActiveOpen: deptCases.Count(c =>
                    c.Status == ComplaintStatus.VerifiedAssigned ||
                    c.Status == ComplaintStatus.Transferred ||
                    c.Status == ComplaintStatus.Reopened ||
                    c.Status == ComplaintStatus.InProgress),
                ResolvedConfirmedOrUpheld: deptCases.Count(c =>
                    c.Status == ComplaintStatus.ResolvedCitizenConfirmed ||
                    c.Status == ComplaintStatus.ResolvedSupervisorUpheld),
                ClosedNoResponse: deptCases.Count(c => c.Status == ComplaintStatus.ClosedNoCitizenResponse),
                OverdueCount: deptCases.Count(c =>
                    _slaService.IsAckOverdue(c, now) || _slaService.IsResolutionOverdue(c, now))));
        }

        var ackMeasured = complaints.Count(c => c.AckSlaMet.HasValue);
        var ackMet = complaints.Count(c => c.AckSlaMet == true);
        var resMeasured = complaints.Count(c => c.ResolutionSlaMet.HasValue);
        var resMet = complaints.Count(c => c.ResolutionSlaMet == true);

        var dto = new OperationalReportDto(
            FromDateUtc: filter.FromDateUtc,
            ToDateUtc: filter.ToDateUtc,
            ScopeLabel: scopeLabel,
            IsCrossDepartment: isCrossDept,
            TotalComplaints: complaints.Count,
            ActiveOpenCount: complaints.Count(c =>
                c.Status == ComplaintStatus.Submitted ||
                c.Status == ComplaintStatus.UnderVerification ||
                c.Status == ComplaintStatus.VerifiedAssigned ||
                c.Status == ComplaintStatus.Transferred ||
                c.Status == ComplaintStatus.Reopened ||
                c.Status == ComplaintStatus.InProgress ||
                c.Status == ComplaintStatus.ReopeningRequested),
            AwaitingCitizenReviewCount: complaints.Count(c => c.Status == ComplaintStatus.AwaitingCitizenReview),
            DisputedCount: complaints.Count(c => c.Status == ComplaintStatus.Disputed),
            ResolvedConfirmedOrUpheldCount: complaints.Count(c =>
                c.Status == ComplaintStatus.ResolvedCitizenConfirmed ||
                c.Status == ComplaintStatus.ResolvedSupervisorUpheld),
            ClosedNoCitizenResponseCount: complaints.Count(c => c.Status == ComplaintStatus.ClosedNoCitizenResponse),
            CancelledOrRejectedCount: complaints.Count(c => c.Status == ComplaintStatus.CancelledOrRejected),
            AckOverdueCount: complaints.Count(c => _slaService.IsAckOverdue(c, now)),
            ResolutionOverdueCount: complaints.Count(c => _slaService.IsResolutionOverdue(c, now)),
            AckSlaMeasuredCount: ackMeasured,
            AckSlaMetCount: ackMet,
            ResolutionSlaMeasuredCount: resMeasured,
            ResolutionSlaMetCount: resMet,
            CountsByStatus: countsByStatus,
            CountsByPriority: countsByPriority,
            CountsByDepartment: deptRows);

        return WorkflowResult<OperationalReportDto>.Ok(dto);
    }

    public async Task<WorkflowResult<CsvExportResult>> ExportOperationalReportCsvAsync(
        ReportFilterInput filter,
        ClaimsPrincipal user)
    {
        var reportResult = await GenerateOperationalReportAsync(filter, user);
        if (!reportResult.Success || reportResult.Value == null)
        {
            return WorkflowResult<CsvExportResult>.Fail(reportResult.ErrorMessage ?? "Could not generate report.");
        }

        var report = reportResult.Value;
        var sb = new StringBuilder();

        // Privacy-safe operational summary CSV (zero citizen PII, zero composite internal scores)
        sb.AppendLine("Section,CategoryOrLabel,TotalCount,ActiveOpen,ResolvedConfirmedOrUpheld,ClosedNoResponse,Overdue");

        sb.AppendLine(CsvRow("Summary", "Scope: " + report.ScopeLabel, report.TotalComplaints, report.ActiveOpenCount,
            report.ResolvedConfirmedOrUpheldCount, report.ClosedNoCitizenResponseCount,
            report.AckOverdueCount + report.ResolutionOverdueCount));

        foreach (var statusRow in report.CountsByStatus)
        {
            sb.AppendLine(CsvRow("ByStatus", statusRow.Label, statusRow.Count, "", "", "", ""));
        }

        foreach (var priorityRow in report.CountsByPriority)
        {
            sb.AppendLine(CsvRow("ByPriority", priorityRow.Label, priorityRow.Count, "", "", "", ""));
        }

        foreach (var deptRow in report.CountsByDepartment)
        {
            sb.AppendLine(CsvRow(
                "ByDepartment",
                $"{deptRow.DepartmentName} ({deptRow.DepartmentCode})",
                deptRow.TotalAssigned,
                deptRow.ActiveOpen,
                deptRow.ResolvedConfirmedOrUpheld,
                deptRow.ClosedNoResponse,
                deptRow.OverdueCount));
        }

        sb.AppendLine(CsvRow("SLA", "Acknowledgment SLA Met / Measured", report.AckSlaMeasuredCount, "", report.AckSlaMetCount, "", report.AckOverdueCount));
        sb.AppendLine(CsvRow("SLA", "Resolution SLA Met / Measured", report.ResolutionSlaMeasuredCount, "", report.ResolutionSlaMetCount, "", report.ResolutionOverdueCount));

        var stamp = _timeProvider.GetUtcNow().UtcDateTime.ToString("yyyyMMddHHmmss");
        var scopeSlug = report.IsCrossDepartment ? "all-departments" : "department";
        var fileName = $"glassdesk-operational-report-{scopeSlug}-{stamp}.csv";
        var bytes = Encoding.UTF8.GetBytes(sb.ToString());

        return WorkflowResult<CsvExportResult>.Ok(new CsvExportResult(fileName, "text/csv; charset=utf-8", bytes));
    }

    public static string SanitizeCsvCell(string? rawValue)
    {
        var value = rawValue ?? string.Empty;
        var trimmedStart = value.TrimStart(' ', '\n');

        if (value.Length > 0 &&
            (FormulaTriggerChars.Contains(value[0]) ||
             (trimmedStart.Length > 0 && FormulaTriggerChars.Contains(trimmedStart[0]))))
        {
            value = "'" + value;
        }

        var needsQuotes = value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r');
        if (needsQuotes)
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }

        return value;
    }

    private static string CsvRow(params object?[] cells)
    {
        return string.Join(",", cells.Select(c => SanitizeCsvCell(c?.ToString())));
    }

    private static WorkflowResult<(bool IsCrossDept, string? EffectiveDeptId)> ResolveAuthorizationScope(
        ReportFilterInput filter,
        ClaimsPrincipal user)
    {
        if (user.IsInRole(UserRole.Administrator.ToString()) || user.IsInRole(UserRole.Supervisor.ToString()))
        {
            string? requestedDept = null;
            if (!string.IsNullOrWhiteSpace(filter.DepartmentId))
            {
                if (!ObjectId.TryParse(filter.DepartmentId, out _))
                {
                    return WorkflowResult<(bool, string?)>.Fail("Validation error: Invalid department filter identifier.");
                }
                requestedDept = filter.DepartmentId;
            }
            return WorkflowResult<(bool, string?)>.Ok((true, requestedDept));
        }

        if (user.IsInRole(UserRole.DepartmentOfficer.ToString()))
        {
            var officerDeptId = user.FindFirstValue("DepartmentId");
            if (string.IsNullOrWhiteSpace(officerDeptId))
            {
                return WorkflowResult<(bool, string?)>.Fail("Unauthorized: Officer is not assigned to any department.");
            }

            // Strictly ignore any client-supplied DepartmentId and force server-side claim
            return WorkflowResult<(bool, string?)>.Ok((false, officerDeptId));
        }

        return WorkflowResult<(bool, string?)>.Fail("Unauthorized: Your role does not have access to operational reports.");
    }
}

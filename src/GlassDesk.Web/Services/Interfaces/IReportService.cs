using System.Security.Claims;
using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Services.Interfaces;

public record ReportFilterInput(
    DateTime? FromDateUtc,
    DateTime? ToDateUtc,
    string? DepartmentId
);

public record ReportCountRow(string Label, int Count);

public record DepartmentReportRow(
    string DepartmentId,
    string DepartmentName,
    string DepartmentCode,
    int TotalAssigned,
    int ActiveOpen,
    int ResolvedConfirmedOrUpheld,
    int ClosedNoResponse,
    int OverdueCount
);

public record OperationalReportDto(
    DateTime? FromDateUtc,
    DateTime? ToDateUtc,
    string ScopeLabel,
    bool IsCrossDepartment,
    int TotalComplaints,
    int ActiveOpenCount,
    int AwaitingCitizenReviewCount,
    int DisputedCount,
    int ResolvedConfirmedOrUpheldCount,
    int ClosedNoCitizenResponseCount,
    int CancelledOrRejectedCount,
    int AckOverdueCount,
    int ResolutionOverdueCount,
    int AckSlaMeasuredCount,
    int AckSlaMetCount,
    int ResolutionSlaMeasuredCount,
    int ResolutionSlaMetCount,
    List<ReportCountRow> CountsByStatus,
    List<ReportCountRow> CountsByPriority,
    List<DepartmentReportRow> CountsByDepartment
);

public record CsvExportResult(
    string FileName,
    string ContentType,
    byte[] ContentBytes
);

public interface IReportService
{
    Task<WorkflowResult<OperationalReportDto>> GenerateOperationalReportAsync(
        ReportFilterInput filter,
        ClaimsPrincipal user);

    Task<WorkflowResult<CsvExportResult>> ExportOperationalReportCsvAsync(
        ReportFilterInput filter,
        ClaimsPrincipal user);
}
using GlassDesk.Web.Models.Dtos;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace GlassDesk.Web.Models.ViewModels;

public class AnalyticsDashboardViewModel
{
    public string Dataset { get; set; } = "real";
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
    public string? SelectedDepartmentId { get; set; }
    public bool CanSelectDataset { get; set; }
    public bool CanFilterAllDepartments { get; set; }
    public bool IsAdmin { get; set; }
    public bool IsSupervisor { get; set; }
    public bool IsDepartmentOfficer { get; set; }
    public string UserDepartmentName { get; set; } = string.Empty;
    public List<SelectListItem> DepartmentOptions { get; set; } = new();
    public IdsAnalyticsReportDto? Report { get; set; }
    public string? ErrorMessage { get; set; }
    public bool IsServiceOffline { get; set; }
}
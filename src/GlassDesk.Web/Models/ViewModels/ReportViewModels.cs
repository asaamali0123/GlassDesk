using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace GlassDesk.Web.Models.ViewModels;

public class OperationalReportPageViewModel
{
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
    public string? SelectedDepartmentId { get; set; }
    public bool CanFilterAllDepartments { get; set; }
    public List<SelectListItem> DepartmentOptions { get; set; } = new();
    public OperationalReportDto? Report { get; set; }
    public string? ErrorMessage { get; set; }
}
using System.Reflection;
using System.Security.Claims;
using System.Text;
using GlassDesk.Web.Controllers;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Xunit;

namespace GlassDesk.Tests;

public class Phase3Module4ReportsTests
{
    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        private readonly Dictionary<string, object?> _data = new();
        public IDictionary<string, object?> LoadTempData(HttpContext context) => _data;

        public void SaveTempData(HttpContext context, IDictionary<string, object?> values)
        {
            _data.Clear();
            foreach (var kv in values)
            {
                _data[kv.Key] = kv.Value;
            }
        }
    }

    private static ClaimsPrincipal CreatePrincipal(
        string id,
        string name,
        UserRole role,
        string? deptId = null,
        string? deptName = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, id),
            new(ClaimTypes.Name, name),
            new(ClaimTypes.Email, $"{id}@glassdesk.local"),
            new(ClaimTypes.Role, role.ToString())
        };
        if (!string.IsNullOrEmpty(deptId))
        {
            claims.Add(new Claim("DepartmentId", deptId));
        }
        if (!string.IsNullOrEmpty(deptName))
        {
            claims.Add(new Claim("DepartmentName", deptName));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }

    private static (ReportsController Controller, GlassDeskDbContext Context) CreateController(ClaimsPrincipal user)
    {
        var settings = Options.Create(new MongoDbSettings
        {
            ConnectionString = "mongodb://localhost:27017",
            DatabaseName = "glassdeskdb"
        });

        var context = new GlassDeskDbContext(settings);
        var loggerFactory = LoggerFactory.Create(b => { });
        var slaService = new SlaService(context, loggerFactory.CreateLogger<SlaService>());
        var reportService = new ReportService(context, slaService, TimeProvider.System);

        var httpContext = new DefaultHttpContext
        {
            User = user
        };

        var controller = new ReportsController(context, reportService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = httpContext
            },
            TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider())
        };

        return (controller, context);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ReportsView_IndexCshtml_ShouldUseOperationalReportPageViewModel_AndExposeExportCsv()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GlassDesk.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);

        var viewPath = Path.Combine(dir!.FullName, "src", "GlassDesk.Web", "Views", "Reports", "Index.cshtml");
        Assert.True(File.Exists(viewPath));

        var content = File.ReadAllText(viewPath);
        Assert.Contains("@model GlassDesk.Web.Models.ViewModels.OperationalReportPageViewModel", content);
        Assert.DoesNotContain("HomeDashboardViewModel", content);
        Assert.Contains("asp-action=\"ExportCsv\"", content);
        Assert.Contains("name=\"fromDate\"", content);
        Assert.Contains("name=\"toDate\"", content);
        Assert.Contains("name=\"departmentId\"", content);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ReportsController_AuthorizeAttribute_ShouldAllowOnlyAdminSupervisorAndDepartmentOfficer()
    {
        var attr = typeof(ReportsController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(attr);
        Assert.Equal("Administrator,Supervisor,DepartmentOfficer", attr!.Roles);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ReportsController_Index_Administrator_ShouldReturnCrossDepartmentModelWithOptions()
    {
        var admin = CreatePrincipal("adm_rep_1", "System Admin", UserRole.Administrator);
        var (controller, _) = CreateController(admin);

        var result = await controller.Index(null, null, null);
        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<OperationalReportPageViewModel>(viewResult.Model);

        Assert.True(model.CanFilterAllDepartments);
        Assert.Null(model.ErrorMessage);
        Assert.NotNull(model.Report);
        Assert.True(model.Report!.IsCrossDepartment);
        Assert.Equal("All Municipal Departments", model.Report.ScopeLabel);
        Assert.True(model.DepartmentOptions.Count >= 5);
        Assert.True(model.Report.CountsByDepartment.Count >= 5);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ReportsController_Index_DepartmentOfficer_ShouldIgnoreQueryDeptAndScopeToOwnDepartment()
    {
        var admin = CreatePrincipal("adm_rep_lookup", "Admin", UserRole.Administrator);
        var (_, context) = CreateController(admin);
        var depts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(depts.Count >= 2);
        var deptA = depts[0];
        var deptB = depts[1];

        var officerA = CreatePrincipal("off_rep_a", "Officer A", UserRole.DepartmentOfficer, deptA.Id, deptA.Name);
        var (controller, _) = CreateController(officerA);

        // Attempt to request deptB via query string; controller/service must ignore it
        var result = await controller.Index(null, null, deptB.Id);
        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<OperationalReportPageViewModel>(viewResult.Model);

        Assert.False(model.CanFilterAllDepartments);
        Assert.Null(model.SelectedDepartmentId);
        Assert.Empty(model.DepartmentOptions);
        Assert.NotNull(model.Report);
        Assert.False(model.Report!.IsCrossDepartment);
        Assert.Equal(deptA.Name, model.Report.ScopeLabel);
        Assert.Single(model.Report.CountsByDepartment);
        Assert.Equal(deptA.Id, model.Report.CountsByDepartment[0].DepartmentId);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ReportsController_Index_InvalidDateRange_ShouldPopulateErrorMessage()
    {
        var supervisor = CreatePrincipal("sup_rep_1", "Supervisor", UserRole.Supervisor);
        var (controller, _) = CreateController(supervisor);

        var from = new DateTime(2026, 12, 10);
        var to = new DateTime(2026, 12, 1);
        var result = await controller.Index(from, to, null);
        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<OperationalReportPageViewModel>(viewResult.Model);

        Assert.Null(model.Report);
        Assert.False(string.IsNullOrWhiteSpace(model.ErrorMessage));
        Assert.Contains("Start date", model.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ReportsController_ExportCsv_ValidRequest_ShouldReturnCsvWithNoSniffHeaderAndNoPii()
    {
        var admin = CreatePrincipal("adm_rep_csv", "Admin", UserRole.Administrator);
        var (controller, context) = CreateController(admin);

        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        const string secretCitizenName = "PRIVATE_CSV_CITIZEN_ZAINAB";
        const string secretTitle = "PRIVATE_CSV_TITLE_LEAK_GUARD";
        var complaint = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            CitizenId = "cit_csv_guard",
            CitizenFullName = secretCitizenName,
            CitizenEmail = "zainab.private@example.com",
            Title = secretTitle,
            Description = "Private description never in aggregate CSV",
            ApproximateArea = "Gulberg III",
            Status = ComplaintStatus.InProgress,
            OfficialPriority = PriorityLevel.High,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            var result = await controller.ExportCsv(null, null, null);
            var fileResult = Assert.IsType<FileContentResult>(result);

            Assert.Equal("text/csv; charset=utf-8", fileResult.ContentType);
            Assert.StartsWith("glassdesk-operational-report-all-departments-", fileResult.FileDownloadName);
            Assert.EndsWith(".csv", fileResult.FileDownloadName);
            Assert.Equal("nosniff", controller.Response.Headers["X-Content-Type-Options"].ToString());

            var csvText = Encoding.UTF8.GetString(fileResult.FileContents);
            Assert.Contains("Section,CategoryOrLabel,TotalCount,ActiveOpen,ResolvedConfirmedOrUpheld,ClosedNoResponse,Overdue", csvText);
            Assert.Contains("Summary,Scope: All Municipal Departments", csvText);
            Assert.Contains("ByDepartment,", csvText);
            Assert.DoesNotContain(secretCitizenName, csvText);
            Assert.DoesNotContain(secretTitle, csvText);
            Assert.DoesNotContain("zainab.private@example.com", csvText);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ReportsController_ExportCsv_DepartmentOfficer_ShouldEnforceOwnDepartmentScope()
    {
        var admin = CreatePrincipal("adm_rep_lookup2", "Admin", UserRole.Administrator);
        var (_, context) = CreateController(admin);
        var depts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(depts.Count >= 2);
        var deptA = depts[0];
        var deptB = depts[1];

        var officerA = CreatePrincipal("off_csv_a", "Officer A", UserRole.DepartmentOfficer, deptA.Id, deptA.Name);
        var (controller, _) = CreateController(officerA);

        var result = await controller.ExportCsv(null, null, deptB.Id);
        var fileResult = Assert.IsType<FileContentResult>(result);
        Assert.StartsWith("glassdesk-operational-report-department-", fileResult.FileDownloadName);

        var csvText = Encoding.UTF8.GetString(fileResult.FileContents);
        Assert.Contains(deptA.Name, csvText);
        Assert.DoesNotContain(deptB.Name, csvText);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ReportsController_ExportCsv_InvalidDates_ShouldRedirectToIndexWithTempDataError()
    {
        var admin = CreatePrincipal("adm_rep_err", "Admin", UserRole.Administrator);
        var (controller, _) = CreateController(admin);

        var result = await controller.ExportCsv(new DateTime(2026, 12, 10), new DateTime(2026, 12, 1), null);
        var redirect = Assert.IsType<RedirectToActionResult>(result);

        Assert.Equal(nameof(ReportsController.Index), redirect.ActionName);
        Assert.NotNull(controller.TempData["ErrorMessage"]);
    }
}
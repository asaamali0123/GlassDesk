using System.Reflection;
using System.Security.Claims;
using System.Text;
using GlassDesk.Web.Controllers;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace GlassDesk.Tests;

public class Phase3Module4DashboardTests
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

    private sealed class RoleAwareFakeOrchestrationService : IAnalyticsOrchestrationService
    {
        public IdsAnalyticsQueryRequest? LastCapturedQuery { get; private set; }

        public Task<WorkflowResult<IdsAnalyticsReportDto>> GetRoleAuthorizedReportAsync(
            IdsAnalyticsQueryRequest query,
            ClaimsPrincipal? user,
            CancellationToken cancellationToken = default)
        {
            var isAdmin = user != null && user.IsInRole(UserRole.Administrator.ToString());
            var isDeptOfficer = user != null && user.IsInRole(UserRole.DepartmentOfficer.ToString());
            var effectiveDataset = isAdmin && query.Dataset == "synthetic" ? "synthetic" : "real";
            var effectiveDept = isDeptOfficer ? user!.FindFirstValue("DepartmentId") : query.DepartmentId;

            LastCapturedQuery = query with { Dataset = effectiveDataset, DepartmentId = effectiveDept };

            var deptList = new List<IdsDepartmentPerformanceDto>
            {
                new()
                {
                    DepartmentId = "dept_ws",
                    DepartmentName = "Water and Sanitation",
                    DepartmentCode = "WS",
                    TotalComplaints = 10,
                    ConfirmedOrUpheldCount = 7,
                    ActiveAssignedCount = 3,
                    CompositeScore = isAdmin ? new IdsCompositeScoreDto { Score = 81.5, CoveredIndicators = 7, IsSufficientCoverage = true, StatusLabel = "Valid (7/7 indicators)" } : null
                },
                new()
                {
                    DepartmentId = "dept_ms",
                    DepartmentName = "Municipal Services",
                    DepartmentCode = "MS",
                    TotalComplaints = 8,
                    ConfirmedOrUpheldCount = 5,
                    ActiveAssignedCount = 2,
                    CompositeScore = isAdmin ? new IdsCompositeScoreDto { Score = 76.0, CoveredIndicators = 7, IsSufficientCoverage = true, StatusLabel = "Valid (7/7 indicators)" } : null
                }
            };

            if (isDeptOfficer && !string.IsNullOrWhiteSpace(effectiveDept))
            {
                deptList = deptList.Where(d => d.DepartmentId == effectiveDept).ToList();
            }

            var report = new IdsAnalyticsReportDto
            {
                IsSynthetic = effectiveDataset == "synthetic",
                SourceDataset = effectiveDataset == "synthetic" ? "synthetic_glassdesk" : "glassdesk_real",
                DatasetVersion = "1.0.0",
                SchemaVersion = "1.0.0",
                GeneratedAtUtc = DateTime.UtcNow,
                AsOfUtc = DateTime.UtcNow,
                TotalRecordsEvaluated = deptList.Sum(d => d.TotalComplaints),
                OverallCompositeScore = isAdmin
                    ? new IdsCompositeScoreDto { Score = 79.0, CoveredIndicators = 7, IsSufficientCoverage = true, StatusLabel = "Valid (7/7 indicators)" }
                    : null,
                OverallIndicators = new IdsSevenIndicatorsDto
                {
                    ResolutionRate = new IdsIndicatorMetricDto { Key = "resolution_rate", Label = "Complaint Resolution Rate", WeightPct = 20, Value = 66.7, DisplayValue = "66.7%", Denominator = 18, SampleCount = 18, IsSufficient = true, NormalizedScore = isAdmin ? 66.7 : null }
                },
                Departments = deptList,
                MonthlyTrends = new List<IdsPeriodTrendBucketDto>
                {
                    new() { PeriodLabel = "2026-10", PeriodType = "monthly", TotalReceived = 10, ConfirmedOrUpheldCount = 6 },
                    new() { PeriodLabel = "2026-11", PeriodType = "monthly", TotalReceived = 8, ConfirmedOrUpheldCount = 6 }
                },
                QuarterlyTrends = new List<IdsPeriodTrendBucketDto>
                {
                    new() { PeriodLabel = "2026-Q4", PeriodType = "quarterly", TotalReceived = 18, ConfirmedOrUpheldCount = 12 }
                }
            };

            return Task.FromResult(WorkflowResult<IdsAnalyticsReportDto>.Ok(report));
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GlassDesk.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static ClaimsPrincipal CreatePrincipal(string id, UserRole role, string? deptId = null, string? deptName = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, id),
            new(ClaimTypes.Name, id),
            new(ClaimTypes.Role, role.ToString())
        };
        if (!string.IsNullOrEmpty(deptId)) claims.Add(new Claim("DepartmentId", deptId));
        if (!string.IsNullOrEmpty(deptName)) claims.Add(new Claim("DepartmentName", deptName));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }

    private static (AnalyticsController Controller, RoleAwareFakeOrchestrationService Orchestrator) CreateController(ClaimsPrincipal user)
    {
        var orchestrator = new RoleAwareFakeOrchestrationService();
        var context = new GlassDeskDbContext(Options.Create(new MongoDbSettings
        {
            ConnectionString = "mongodb://localhost:27017",
            DatabaseName = "glassdeskdb"
        }));

        var httpContext = new DefaultHttpContext { User = user };
        var controller = new AnalyticsController(orchestrator, context, NullLogger<AnalyticsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
            TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider())
        };

        return (controller, orchestrator);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void OfflineChartAsset_ShouldExistNonEmpty_AndViewsMustNotUseExternalCdns()
    {
        var root = FindRepoRoot();
        var chartPath = Path.Combine(root, "src", "GlassDesk.Web", "wwwroot", "lib", "chartjs", "chart.umd.min.js");
        var licensePath = Path.Combine(root, "src", "GlassDesk.Web", "wwwroot", "lib", "chartjs", "LICENSE.md");

        Assert.True(File.Exists(chartPath));
        Assert.True(new FileInfo(chartPath).Length > 50_000, "chart.umd.min.js must not be an empty placeholder.");
        Assert.True(File.Exists(licensePath));

        var viewFiles = new[]
        {
            Path.Combine(root, "src", "GlassDesk.Web", "Views", "Analytics", "Index.cshtml"),
            Path.Combine(root, "src", "GlassDesk.Web", "Views", "Analytics", "Department.cshtml"),
            Path.Combine(root, "src", "GlassDesk.Web", "Views", "Analytics", "PrintReport.cshtml"),
            Path.Combine(root, "src", "GlassDesk.Web", "Views", "Home", "Index.cshtml"),
            Path.Combine(root, "src", "GlassDesk.Web", "Views", "Shared", "_Layout.cshtml"),
        };

        foreach (var file in viewFiles)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("https://cdn.", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("http://cdn.", text, StringComparison.OrdinalIgnoreCase);
        }

        // Verify PrintReport & Index guards and Back button
        var printHtml = File.ReadAllText(viewFiles[2]);
        Assert.Contains("Back to Analytics", printHtml);
        Assert.Contains("@if (Model.IsAdmin)", printHtml);

        var indexHtml = File.ReadAllText(viewFiles[0]);
        Assert.DoesNotContain("$S =", indexHtml);
        Assert.Contains("Quarterly", indexHtml);
        Assert.Contains("ExportCsv", indexHtml);

        var homeHtml = File.ReadAllText(viewFiles[3]);
        Assert.DoesNotContain("CompositeScore", homeHtml);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void AnalyticsController_AuthorizeAttribute_ShouldRestrictAccess()
    {
        var attr = typeof(AnalyticsController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(attr);
        Assert.Equal("Administrator,Supervisor,DepartmentOfficer", attr!.Roles);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyticsController_Index_SupervisorCannotSelectSyntheticOrSeeCompositeScore()
    {
        var supervisor = CreatePrincipal("sup_dash", UserRole.Supervisor);
        var (controller, orchestrator) = CreateController(supervisor);

        var result = await controller.Index("synthetic", null, null, null);
        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<AnalyticsDashboardViewModel>(view.Model);

        Assert.False(model.IsAdmin);
        Assert.False(model.CanSelectDataset);
        Assert.Equal("real", model.Dataset);
        Assert.Equal("real", orchestrator.LastCapturedQuery!.Dataset);
        Assert.NotNull(model.Report);
        Assert.Null(model.Report!.OverallCompositeScore);
        Assert.All(model.Report.Departments, d => Assert.Null(d.CompositeScore));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyticsController_Index_DepartmentOfficerRedirectedToDepartmentView()
    {
        var officer = CreatePrincipal("off_dash", UserRole.DepartmentOfficer, "dept_ws", "Water and Sanitation");
        var (controller, _) = CreateController(officer);

        var result = await controller.Index("synthetic", null, null, "dept_ms");
        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(AnalyticsController.Department), redirect.ActionName);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyticsController_PrintReport_DepartmentOfficerScopedToOwnDept_AndNoComposite()
    {
        var officer = CreatePrincipal("off_print", UserRole.DepartmentOfficer, "dept_ws", "Water and Sanitation");
        var (controller, orchestrator) = CreateController(officer);

        var result = await controller.PrintReport("synthetic", null, null, "dept_ms");
        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<AnalyticsDashboardViewModel>(view.Model);

        Assert.True(model.IsDepartmentOfficer);
        Assert.False(model.IsAdmin);
        Assert.Equal("real", model.Dataset);
        Assert.Equal("dept_ws", model.SelectedDepartmentId);
        Assert.Equal("dept_ws", orchestrator.LastCapturedQuery!.DepartmentId);
        Assert.Single(model.Report!.Departments);
        Assert.Null(model.Report.OverallCompositeScore);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyticsController_ExportCsv_SupervisorDoesNotReceiveCompositeScore()
    {
        var supervisor = CreatePrincipal("sup_csv", UserRole.Supervisor);
        var (controller, _) = CreateController(supervisor);

        var result = await controller.ExportCsv("synthetic", null, null, null);
        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("nosniff", controller.Response.Headers["X-Content-Type-Options"].ToString());

        var csv = Encoding.UTF8.GetString(file.FileContents);
        Assert.Contains("REAL", csv);
        Assert.DoesNotContain("SYNTHETIC", csv);
        Assert.Contains("Restricted", csv);
        Assert.Contains("Admin-Only", csv);
        Assert.DoesNotContain("79.00", csv);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyticsController_ExportCsv_AdminReceivesSyntheticAndCompositeScore()
    {
        var admin = CreatePrincipal("adm_csv", UserRole.Administrator);
        var (controller, _) = CreateController(admin);

        var result = await controller.ExportCsv("synthetic", null, null, null);
        var file = Assert.IsType<FileContentResult>(result);
        var csv = Encoding.UTF8.GetString(file.FileContents);

        Assert.Contains("SYNTHETIC", csv);
        Assert.Contains("Composite=79.00", csv);
        Assert.Contains("81.50", csv);
    }
}
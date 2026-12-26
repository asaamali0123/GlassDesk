using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.RegularExpressions;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace GlassDesk.Tests;

public class Module2Point5StabilizationTests
{
    private sealed class StubWebHostEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "GlassDesk.Web";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static ClaimsPrincipal CreatePrincipal(string id, string name, UserRole role, string? deptId = null)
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
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }

    private static byte[] CreateJpegPayload(int totalBytes)
    {
        var bytes = new byte[totalBytes];
        bytes[0] = 0xFF;
        bytes[1] = 0xD8;
        bytes[2] = 0xFF;
        bytes[3] = 0xE0;
        return bytes;
    }

    private static MultipartFormDataContent BuildMultipartContent(IEnumerable<(string FileName, byte[] Content)> files)
    {
        var form = new MultipartFormDataContent();
        foreach (var (fileName, content) in files)
        {
            var fileContent = new ByteArrayContent(content);
            fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("image/jpeg");
            form.Add(fileContent, "Files", fileName);
        }
        return form;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "GlassDesk.Web")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing src/GlassDesk.Web.");
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task VerifyAndAssign_ConcurrentRequests_AtomicCAS_ShouldAllowOnlyOne()
    {
        var settings = Options.Create(new MongoDbSettings { ConnectionString = "mongodb://localhost:27017", DatabaseName = "glassdeskdb" });
        var context = new GlassDeskDbContext(settings);
        var logger = LoggerFactory.Create(b => { }).CreateLogger<ComplaintWorkflowService>();
        var service = new ComplaintWorkflowService(context, logger);

        var depts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(depts.Count >= 2);

        var complaint = new Complaint
        {
            PublicComplaintId = $"GD-M25-CAS1-{Guid.NewGuid():N}"[..18],
            CitizenId = "cit_cas",
            Title = "Concurrent Verify Test",
            Description = "Testing atomic verification CAS protection.",
            ApproximateArea = "Sector F-8",
            Status = ComplaintStatus.Submitted,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            var verifier1 = CreatePrincipal("ver_1", "Verifier 1", UserRole.VerificationOfficer);
            var verifier2 = CreatePrincipal("ver_2", "Verifier 2", UserRole.VerificationOfficer);

            var task1 = service.VerifyAndAssignAsync(
                new VerifyAndAssignInput(complaint.Id, depts[0].Id, PriorityLevel.High, "First concurrent verification."),
                verifier1);
            var task2 = service.VerifyAndAssignAsync(
                new VerifyAndAssignInput(complaint.Id, depts[1].Id, PriorityLevel.Normal, "Second concurrent verification."),
                verifier2);

            var results = await Task.WhenAll(task1, task2);

            Assert.Equal(1, results.Count(r => r.Success));
            Assert.Equal(1, results.Count(r => !r.Success));

            var actions = await context.ComplaintActions
                .Find(a => a.ComplaintId == complaint.Id && a.ActionType == "Verification & Routing")
                .ToListAsync();
            Assert.Single(actions);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == complaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AddProgressUpdate_ConcurrentWithTransferAndResolution_ShouldPreventStaleActions()
    {
        var settings = Options.Create(new MongoDbSettings { ConnectionString = "mongodb://localhost:27017", DatabaseName = "glassdeskdb" });
        var context = new GlassDeskDbContext(settings);
        var logger = LoggerFactory.Create(b => { }).CreateLogger<ComplaintWorkflowService>();
        var service = new ComplaintWorkflowService(context, logger);

        var depts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(depts.Count >= 2);
        var dept = depts[0];
        var otherDept = depts[1];

        var complaint = new Complaint
        {
            PublicComplaintId = $"GD-M25-CAS2-{Guid.NewGuid():N}"[..18],
            CitizenId = "cit_cas2",
            Title = "Concurrent Progress Test",
            Description = "Testing atomic progress update CAS and post-insert verification.",
            ApproximateArea = "Sector G-9",
            Status = ComplaintStatus.InProgress,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            var officer = CreatePrincipal("off_1", "Officer", UserRole.DepartmentOfficer, dept.Id);

            // Case 1: Concurrent transfer changes status to Transferred
            await context.Complaints.UpdateOneAsync(
                c => c.Id == complaint.Id,
                Builders<Complaint>.Update.Set(c => c.Status, ComplaintStatus.Transferred));

            var afterTransfer = await service.AddProgressUpdateAsync(
                new AddProgressUpdateInput(complaint.Id, "Stale progress update during transfer."),
                officer);
            Assert.False(afterTransfer.Success);

            // Case 2: Concurrent resolution changes status to AwaitingCitizenReview
            await context.Complaints.UpdateOneAsync(
                c => c.Id == complaint.Id,
                Builders<Complaint>.Update.Set(c => c.Status, ComplaintStatus.AwaitingCitizenReview));

            var afterResolution = await service.AddProgressUpdateAsync(
                new AddProgressUpdateInput(complaint.Id, "Stale progress update during resolution."),
                officer);
            Assert.False(afterResolution.Success);

            // Case 3: Parallel progress update vs transfer while InProgress
            await context.Complaints.UpdateOneAsync(
                c => c.Id == complaint.Id,
                Builders<Complaint>.Update.Set(c => c.Status, ComplaintStatus.InProgress));

            var progressTask = service.AddProgressUpdateAsync(
                new AddProgressUpdateInput(complaint.Id, "Parallel operational progress update."),
                officer);
            var transferTask = service.TransferComplaintAsync(
                new TransferComplaintInput(complaint.Id, otherDept.Id, "Concurrent transfer to destination department."),
                officer);

            await Task.WhenAll(progressTask, transferTask);
            var transferResult = await transferTask;
            Assert.True(transferResult.Success);

            var finalActions = await context.ComplaintActions
                .Find(a => a.ComplaintId == complaint.Id)
                .SortBy(a => a.TimestampUtc)
                .ToListAsync();

            var transferAction = finalActions.Single(a => a.ActionType == "Department Transfer");
            Assert.DoesNotContain(finalActions, a =>
                a.ActionType == "Progress Update" && a.TimestampUtc > transferAction.TimestampUtc);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == complaint.Id);
            await context.Notifications.DeleteManyAsync(n => n.ComplaintId == complaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Notification_MultipleSupervisors_StrictAudienceIsolation_AndTransferExclusion_ShouldHold()
    {
        var settings = Options.Create(new MongoDbSettings { ConnectionString = "mongodb://localhost:27017", DatabaseName = "glassdeskdb" });
        var context = new GlassDeskDbContext(settings);
        var logger = LoggerFactory.Create(b => { }).CreateLogger<NotificationService>();
        var notificationService = new NotificationService(context, logger);

        var sup1Id = $"sup_iso_1_{Guid.NewGuid():N}"[..20];
        var sup2Id = $"sup_iso_2_{Guid.NewGuid():N}"[..20];
        var sup1 = CreatePrincipal(sup1Id, "Supervisor One", UserRole.Supervisor);
        var sup2 = CreatePrincipal(sup2Id, "Supervisor Two", UserRole.Supervisor);

        var complaint = new Complaint
        {
            Id = ObjectId.GenerateNewId().ToString(),
            PublicComplaintId = $"GD-M25-ISO-{Guid.NewGuid():N}"[..18],
            CitizenId = "cit_iso",
            Title = "Strict Supervisor Isolation Test",
            Status = ComplaintStatus.Disputed,
            CreatedAtUtc = DateTime.UtcNow
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            var personalNotifForSup1 = new Notification
            {
                Id = ObjectId.GenerateNewId().ToString(),
                RecipientUserId = sup1Id,
                TargetRole = UserRole.Supervisor,
                ComplaintId = complaint.Id,
                PublicComplaintId = complaint.PublicComplaintId,
                NotificationType = "DisputeReviewRequired",
                Title = "Personal Sup 1 Alert",
                Message = "Direct note for Supervisor 1",
                IsRead = false,
                CreatedAtUtc = DateTime.UtcNow
            };

            var broadcastNotif = new Notification
            {
                Id = ObjectId.GenerateNewId().ToString(),
                RecipientUserId = null,
                TargetRole = UserRole.Supervisor,
                ComplaintId = complaint.Id,
                PublicComplaintId = complaint.PublicComplaintId,
                NotificationType = "DisputeReviewRequired",
                Title = "Supervisor Broadcast Alert",
                Message = "General broadcast for all supervisors",
                IsRead = false,
                CreatedAtUtc = DateTime.UtcNow
            };

            await context.Notifications.InsertManyAsync(new[] { personalNotifForSup1, broadcastNotif });

            var notifsSup1 = await notificationService.GetUserNotificationsAsync(sup1);
            var notifsSup2 = await notificationService.GetUserNotificationsAsync(sup2);

            Assert.Contains(notifsSup1, n => n.Id == personalNotifForSup1.Id);
            Assert.Contains(notifsSup1, n => n.Id == broadcastNotif.Id);

            Assert.Contains(notifsSup2, n => n.Id == broadcastNotif.Id);
            Assert.DoesNotContain(notifsSup2, n => n.Id == personalNotifForSup1.Id);

            var depts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
            Assert.True(depts.Count >= 2);
            await notificationService.CreateTransferNotificationsAsync(complaint, depts[0].Name, depts[1].Id, depts[1].Name);

            var sup1AfterTransfer = await notificationService.GetUserNotificationsAsync(sup1);
            var sup2AfterTransfer = await notificationService.GetUserNotificationsAsync(sup2);
            Assert.DoesNotContain(sup1AfterTransfer, n => n.NotificationType == "ComplaintTransferred");
            Assert.DoesNotContain(sup2AfterTransfer, n => n.NotificationType == "ComplaintTransferred");
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
            await context.Notifications.DeleteManyAsync(n => n.ComplaintId == complaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Evidence_MultipartBoundaryTests_MaxValid5x10MBBatchPasses_AndOversizedRejected()
    {
        var mongoSettings = Options.Create(new MongoDbSettings { ConnectionString = "mongodb://localhost:27017", DatabaseName = "glassdeskdb" });
        var tempRoot = Path.Combine(Path.GetTempPath(), $"GlassDesk_M25_Ev_{Guid.NewGuid():N}");
        var storageOptions = Options.Create(new EvidenceStorageSettings
        {
            RootPath = tempRoot,
            MaxFileSizeBytes = 10 * 1024 * 1024,
            MaxFilesPerRequest = 5,
            MaxFilesPerComplaint = 20
        });

        var context = new GlassDeskDbContext(mongoSettings);
        var storage = new LocalProtectedEvidenceStorage(tempRoot);
        var evidenceService = new EvidenceService(context, storage, storageOptions, LoggerFactory.Create(b => { }).CreateLogger<EvidenceService>());

        const long configuredLimit = EvidenceStorageSettings.DefaultMaxMultipartRequestBodyBytes; // 55 MB

        // Verify Program.cs configures the 55 MB limit on both FormOptions and Kestrel
        var programCs = await File.ReadAllTextAsync(Path.Combine(FindRepoRoot(), "src", "GlassDesk.Web", "Program.cs"));
        Assert.Contains("MultipartBodyLengthLimit = EvidenceStorageSettings.DefaultMaxMultipartRequestBodyBytes", programCs);
        Assert.Contains("MaxRequestBodySize = EvidenceStorageSettings.DefaultMaxMultipartRequestBodyBytes", programCs);

        // Start real ephemeral Kestrel server mirroring Program.cs multipart limits
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = configuredLimit);
        builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = configuredLimit);

        await using var app = builder.Build();
        app.MapPost("/upload-test", async (HttpRequest req) =>
        {
            var form = await req.ReadFormAsync();
            var check = evidenceService.ValidateUploadBatch(form.Files);
            return check.Success ? Results.Ok(form.Files.Count) : Results.BadRequest(check.ErrorMessage);
        });

        await app.StartAsync();

        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
            client.DefaultRequestHeaders.ExpectContinue = true;

            var maxTenMbFile = CreateJpegPayload(10 * 1024 * 1024);

            // 1. Exact maximum valid batch: 5 x 10 MB (52,428,800 bytes + multipart overhead) -> 200 OK
            using (var maxBatchContent = BuildMultipartContent(Enumerable.Range(1, 5).Select(i => ($"max_{i}.jpg", maxTenMbFile))))
            {
                var maxResponse = await client.PostAsync("/upload-test", maxBatchContent);
                Assert.Equal(HttpStatusCode.OK, maxResponse.StatusCode);
                Assert.Equal("5", await maxResponse.Content.ReadAsStringAsync());
            }

            // 2. Oversized request (> 55 MB total: 6 x 10 MB) -> rejected by Kestrel with 413 Payload Too Large
            using (var oversizedRequestContent = BuildMultipartContent(Enumerable.Range(1, 6).Select(i => ($"over_{i}.jpg", maxTenMbFile))))
            {
                var oversizedResponse = await client.PostAsync("/upload-test", oversizedRequestContent);
                Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversizedResponse.StatusCode);
            }

            // 3. Single file 10 MB + 1 byte passes 55 MB Kestrel limit, then rejected by EvidenceService -> 400 Bad Request
            using (var overSingleContent = BuildMultipartContent(new[] { ("too_big.jpg", CreateJpegPayload((10 * 1024 * 1024) + 1)) }))
            {
                var singleResponse = await client.PostAsync("/upload-test", overSingleContent);
                Assert.Equal(HttpStatusCode.BadRequest, singleResponse.StatusCode);
                var body = await singleResponse.Content.ReadAsStringAsync();
                Assert.Contains("maximum allowed size", body);
            }

            // 4. 6 small valid files pass 55 MB Kestrel limit, then rejected by EvidenceService -> 400 Bad Request
            var smallJpeg = CreateJpegPayload(1024);
            using (var sixSmallContent = BuildMultipartContent(Enumerable.Range(1, 6).Select(i => ($"small_{i}.jpg", smallJpeg))))
            {
                var sixResponse = await client.PostAsync("/upload-test", sixSmallContent);
                Assert.Equal(HttpStatusCode.BadRequest, sixResponse.StatusCode);
                var body = await sixResponse.Content.ReadAsStringAsync();
                Assert.Contains("at most 5", body);
            }
        }
        finally
        {
            await app.StopAsync();
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task DemoCredentials_ShouldBeGuardedOutsideDevelopment_WhileProductionStillSeedsCoreCatalogAndIndexes()
    {
        var loginPath = Path.Combine(FindRepoRoot(), "src", "GlassDesk.Web", "Views", "Account", "Login.cshtml");
        var loginMarkup = await File.ReadAllTextAsync(loginPath);
        Assert.DoesNotContain("GlassDesk2026!Pass", loginMarkup, StringComparison.Ordinal);
        Assert.DoesNotContain("citizen@glassdesk.local", loginMarkup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("admin@glassdesk.local", loginMarkup, StringComparison.OrdinalIgnoreCase);

        var tempDbName = $"glassdeskdb_m25_seed_{Guid.NewGuid():N}";
        var settings = Options.Create(new MongoDbSettings
        {
            ConnectionString = "mongodb://localhost:27017",
            DatabaseName = tempDbName
        });
        var client = new MongoClient("mongodb://localhost:27017");

        try
        {
            var prodContext = new GlassDeskDbContext(settings);
            var prodSeeder = new DatabaseSeeder(
                prodContext,
                new PasswordService(),
                new StubWebHostEnvironment { EnvironmentName = Environments.Production },
                LoggerFactory.Create(b => { }).CreateLogger<DatabaseSeeder>());

            await prodSeeder.SeedAsync();

            Assert.Equal(5, await prodContext.Departments.CountDocumentsAsync(_ => true));
            Assert.Equal(14, await prodContext.Categories.CountDocumentsAsync(_ => true));
            Assert.Equal(0, await prodContext.Users.CountDocumentsAsync(_ => true));
            Assert.Equal(0, await prodContext.ChatConversations.CountDocumentsAsync(_ => true));
            Assert.Equal(0, await prodContext.ChatMessages.CountDocumentsAsync(_ => true));

            var complaintIndexNames = (await (await prodContext.Complaints.Indexes.ListAsync()).ToListAsync())
                .Select(doc => doc["name"].AsString).ToList();
            Assert.Contains("ux_complaints_public_id", complaintIndexNames);
            Assert.Contains("ix_complaints_review_deadline", complaintIndexNames);

            var notifIndexNames = (await (await prodContext.Notifications.Indexes.ListAsync()).ToListAsync())
                .Select(doc => doc["name"].AsString).ToList();
            Assert.Contains("ux_notifications_event_key", notifIndexNames);

            var feedbackIndexNames = (await (await prodContext.ComplaintFeedbacks.Indexes.ListAsync()).ToListAsync())
                .Select(doc => doc["name"].AsString).ToList();
            Assert.Contains("ux_feedback_complaint_id", feedbackIndexNames);

            var devSeeder = new DatabaseSeeder(
                prodContext,
                new PasswordService(),
                new StubWebHostEnvironment { EnvironmentName = Environments.Development },
                LoggerFactory.Create(b => { }).CreateLogger<DatabaseSeeder>());

            await devSeeder.SeedAsync();
            Assert.Equal(6, await prodContext.Users.CountDocumentsAsync(_ => true));
            Assert.Equal(2, await prodContext.ChatConversations.CountDocumentsAsync(_ => true));
            Assert.Equal(6, await prodContext.ChatMessages.CountDocumentsAsync(_ => true));

            var demoChatComplaints = await prodContext.Complaints
                .Find(c => c.Title.StartsWith("Demo case chat:"))
                .ToListAsync();
            Assert.Equal(2, demoChatComplaints.Count);
            Assert.All(demoChatComplaints, complaint =>
                Assert.Matches(new Regex(@"^GD-\d{8}-[2-9A-HJ-NP-Z]{4}$"), complaint.PublicComplaintId));

            // Demo chat seeding is idempotent and never duplicates existing conversations or messages.
            await devSeeder.SeedAsync();
            Assert.Equal(2, await prodContext.ChatConversations.CountDocumentsAsync(_ => true));
            Assert.Equal(6, await prodContext.ChatMessages.CountDocumentsAsync(_ => true));
        }
        finally
        {
            await client.DropDatabaseAsync(tempDbName);
        }
    }
}
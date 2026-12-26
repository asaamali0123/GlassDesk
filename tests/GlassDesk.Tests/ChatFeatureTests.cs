using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GlassDesk.Web.Controllers;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using GlassDesk.Web.Services.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace GlassDesk.Tests;

public class ChatFeatureTests : IAsyncLifetime
{
    private const string DeptWater = "dept_water_test";
    private const string DeptRoads = "dept_roads_test";

    private static readonly byte[] ValidJpegBytes =
        { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01 };

    private static readonly byte[] ValidPngBytes =
        { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D };

    private static readonly byte[] ValidPdfBytes =
        Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%%EOF");

    private ChatHarness _harness = null!;

    public async Task InitializeAsync()
    {
        _harness = await ChatHarness.CreateAsync();
    }

    public async Task DisposeAsync()
    {
        await _harness.DisposeAsync();
    }

    private readonly record struct TestCitizen(string Id, string Name, string Email);

    private sealed class ChatHarness : IAsyncDisposable
    {
        public required GlassDeskDbContext Context { get; init; }
        public required ChatService Service { get; init; }
        public required LocalProtectedEvidenceStorage Storage { get; init; }
        public required EvidenceStorageSettings Settings { get; init; }
        public required string EvidenceRoot { get; init; }
        public required string DatabaseName { get; init; }

        public static async Task<ChatHarness> CreateAsync()
        {
            const string connectionString = "mongodb://localhost:27017";
            var databaseName = $"glassdesk_chat_test_{Guid.NewGuid():N}";
            var mongoSettings = Options.Create(new MongoDbSettings
            {
                ConnectionString = connectionString,
                DatabaseName = databaseName
            });

            var evidenceRoot = Path.Combine(Path.GetTempPath(), $"GlassDesk_Chat_Tests_{Guid.NewGuid():N}");
            var settings = new EvidenceStorageSettings
            {
                RootPath = evidenceRoot,
                MaxFileSizeBytes = 10 * 1024 * 1024,
                MaxFilesPerRequest = 5,
                MaxFilesPerComplaint = 20
            };

            var context = new GlassDeskDbContext(mongoSettings);
            await context.EnsureIndexesAsync();

            var storage = new LocalProtectedEvidenceStorage(evidenceRoot);
            var logger = LoggerFactory.Create(_ => { }).CreateLogger<ChatService>();
            var service = new ChatService(
                context,
                storage,
                Options.Create(settings),
                TimeProvider.System,
                logger);

            return new ChatHarness
            {
                Context = context,
                Service = service,
                Storage = storage,
                Settings = settings,
                EvidenceRoot = evidenceRoot,
                DatabaseName = databaseName
            };
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                var client = new MongoClient("mongodb://localhost:27017");
                await client.DropDatabaseAsync(DatabaseName);
            }
            finally
            {
                if (Directory.Exists(EvidenceRoot))
                {
                    Directory.Delete(EvidenceRoot, recursive: true);
                }
            }
        }
    }

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        private Dictionary<string, object> _store = new();

        public IDictionary<string, object> LoadTempData(HttpContext context) => _store;

        public void SaveTempData(HttpContext context, IDictionary<string, object> values)
        {
            _store = new Dictionary<string, object>(values);
        }
    }

    private static ClaimsPrincipal CreatePrincipal(
        string userId,
        string name,
        UserRole role,
        string? departmentId = null,
        string? email = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new(ClaimTypes.Name, name),
            new(ClaimTypes.Email, email ?? $"{userId}@glassdesk.local"),
            new(ClaimTypes.Role, role.ToString())
        };
        if (!string.IsNullOrWhiteSpace(departmentId))
        {
            claims.Add(new Claim("DepartmentId", departmentId));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }

    private static ClaimsPrincipal CitizenPrincipal(TestCitizen citizen) =>
        CreatePrincipal(citizen.Id, citizen.Name, UserRole.Citizen, email: citizen.Email);

    private static ClaimsPrincipal VerifierPrincipal() =>
        CreatePrincipal("verifier_1", "Vera Verifier", UserRole.VerificationOfficer);

    private static ClaimsPrincipal DeptOfficerPrincipal(string departmentId = DeptWater, string userId = "officer_water") =>
        CreatePrincipal(userId, "Dana Water", UserRole.DepartmentOfficer, departmentId);

    private static string UniquePublicId() =>
        $"GD-TEST-{Guid.NewGuid():N}"[..18].ToUpperInvariant();

    private async Task<Complaint> InsertComplaintAsync(
        TestCitizen citizen,
        ComplaintStatus status,
        string? departmentId = null,
        string? departmentName = null,
        string? publicComplaintId = null,
        string? title = null)
    {
        var now = DateTime.UtcNow;
        var department = departmentId == DeptWater ? "Water & Sanitation" : departmentId == DeptRoads ? "Roads" : departmentName;
        var complaint = new Complaint
        {
            Id = ObjectId.GenerateNewId().ToString(),
            PublicComplaintId = publicComplaintId ?? UniquePublicId(),
            CitizenId = citizen.Id,
            CitizenFullName = citizen.Name,
            CitizenEmail = citizen.Email,
            Title = title ?? "Broken street light near main market",
            Description = "A detailed description of the civic issue used for chat testing.",
            ApproximateArea = "Block C",
            CategoryId = ObjectId.GenerateNewId().ToString(),
            CategoryName = "Street Lighting",
            CitizenUrgency = UrgencyLevel.Normal,
            Status = status,
            AssignedDepartmentId = departmentId,
            AssignedDepartmentName = department,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        await _harness.Context.Complaints.InsertOneAsync(complaint);
        return complaint;
    }

    private static IFormFile CreateFormFile(string fileName, byte[] content, string contentType = "application/octet-stream")
    {
        var stream = new MemoryStream(content);
        return new FormFile(stream, 0, content.Length, "files", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };
    }

    private static async Task<ChatMessageBundle> SendTextAsync(
        ChatService service,
        string conversationId,
        ClaimsPrincipal sender,
        string body)
    {
        var result = await service.SendMessageAsync(conversationId, body, null, sender);
        Assert.True(result.Success, result.ErrorMessage);
        return result.Value!;
    }

    private sealed class StubUrlHelper : IUrlHelper
    {
        public ActionContext ActionContext { get; } = new();

        public string? Action(UrlActionContext actionContext)
        {
            var path = $"/{actionContext.Controller}/{actionContext.Action}";
            var values = actionContext.Values;
            if (values is not null)
            {
                var idProperty = values.GetType().GetProperty("id");
                var id = idProperty?.GetValue(values)?.ToString();
                if (!string.IsNullOrWhiteSpace(id))
                {
                    path += "/" + id;
                }
            }
            return path;
        }

        public string? Content(string? contentPath) => contentPath;

        public bool IsLocalUrl(string? url) => !string.IsNullOrWhiteSpace(url) && url.StartsWith('/');

        public string? RouteUrl(UrlRouteContext routeContext) => "/";

        public string? Link(string? routeName, object? values) => "/";
    }

    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    private static JsonDocument ParseJsonResult(JsonResult result) =>
        JsonDocument.Parse(JsonSerializer.Serialize(result.Value, WebJsonOptions));

    private ChatController CreateController(
        IChatService? service = null,
        ClaimsPrincipal? user = null)
    {
        var controller = new ChatController(
            service ?? _harness.Service,
            Options.Create(_harness.Settings));

        var httpContext = new DefaultHttpContext();
        if (user != null)
        {
            httpContext.User = user;
        }

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = httpContext
        };
        controller.Url = new StubUrlHelper();
        controller.TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider());
        return controller;
    }

    // =========================================================================
    // Access policy and credential search
    // =========================================================================

    [Theory]
    [InlineData(ComplaintStatus.Submitted, true)]
    [InlineData(ComplaintStatus.UnderVerification, true)]
    [InlineData(ComplaintStatus.AwaitingCitizenInformation, true)]
    [InlineData(ComplaintStatus.VerifiedAssigned, false)]
    [InlineData(ComplaintStatus.InProgress, false)]
    [InlineData(ComplaintStatus.AwaitingCitizenReview, false)]
    [InlineData(ComplaintStatus.ResolvedCitizenConfirmed, false)]
    [InlineData(ComplaintStatus.CancelledOrRejected, false)]
    [Trait("Category", "Unit")]
    public void ChatAccessPolicy_VerificationOfficer_OnlyAllowedDuringTriage(ComplaintStatus status, bool expected)
    {
        var complaint = new Complaint { Id = ObjectId.GenerateNewId().ToString(), Status = status };
        var allowed = ChatAccessPolicy.CanAccess(
            complaint,
            UserRole.VerificationOfficer,
            "verifier_1",
            null,
            out var denialReason);

        Assert.Equal(expected, allowed);
        if (!expected)
        {
            Assert.Contains("Unauthorized", denialReason);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ChatAccessPolicy_DepartmentAndCitizenIsolation_IsEnforced()
    {
        var complaint = new Complaint
        {
            Id = ObjectId.GenerateNewId().ToString(),
            CitizenId = "citizen_owner",
            AssignedDepartmentId = DeptWater,
            Status = ComplaintStatus.InProgress
        };

        Assert.True(ChatAccessPolicy.CanAccess(complaint, UserRole.Citizen, "citizen_owner", null, out _));
        Assert.False(ChatAccessPolicy.CanAccess(complaint, UserRole.Citizen, "citizen_other", null, out _));
        Assert.True(ChatAccessPolicy.CanAccess(complaint, UserRole.DepartmentOfficer, "officer_1", DeptWater, out _));
        Assert.False(ChatAccessPolicy.CanAccess(complaint, UserRole.DepartmentOfficer, "officer_2", DeptRoads, out _));
        Assert.False(ChatAccessPolicy.CanAccess(complaint, UserRole.DepartmentOfficer, "officer_3", null, out _));
        Assert.False(ChatAccessPolicy.CanAccess(complaint, UserRole.VerificationOfficer, "verifier_1", null, out _));
        Assert.False(ChatAccessPolicy.CanAccess(complaint, UserRole.Supervisor, "supervisor_1", null, out _));
        Assert.False(ChatAccessPolicy.CanAccess(complaint, UserRole.Administrator, "admin_1", null, out _));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Inbox_CredentialSearch_ReturnsOnlyCasesInOfficerScope()
    {
        var citizen = new TestCitizen("cit_001", "Ahmed Khan", "ahmed.khan@example.com");
        var triage = await InsertComplaintAsync(citizen, ComplaintStatus.Submitted);
        var water = await InsertComplaintAsync(citizen, ComplaintStatus.InProgress, DeptWater);
        var roads = await InsertComplaintAsync(citizen, ComplaintStatus.InProgress, DeptRoads);

        var verifierInbox = (await _harness.Service.GetInboxAsync("ahmed.khan@example.com", VerifierPrincipal())).Value!;
        Assert.True(verifierInbox.HasSearched);
        Assert.Null(verifierInbox.SearchError);
        Assert.Single(verifierInbox.SearchResults);
        Assert.Equal(triage.Id, verifierInbox.SearchResults[0].Complaint.Id);

        var waterByEmail = (await _harness.Service.GetInboxAsync("khan@example", DeptOfficerPrincipal(DeptWater))).Value!;
        Assert.Single(waterByEmail.SearchResults);
        Assert.Equal(water.Id, waterByEmail.SearchResults[0].Complaint.Id);

        var waterByName = (await _harness.Service.GetInboxAsync("Ahmed", DeptOfficerPrincipal(DeptWater))).Value!;
        Assert.Single(waterByName.SearchResults);
        Assert.Equal(water.Id, waterByName.SearchResults[0].Complaint.Id);

        var waterByRef = (await _harness.Service.GetInboxAsync(water.PublicComplaintId, DeptOfficerPrincipal(DeptWater))).Value!;
        Assert.Single(waterByRef.SearchResults);
        Assert.Equal(water.Id, waterByRef.SearchResults[0].Complaint.Id);

        var waterByCitizenId = (await _harness.Service.GetInboxAsync("cit_001", DeptOfficerPrincipal(DeptWater))).Value!;
        Assert.Single(waterByCitizenId.SearchResults);
        Assert.Equal(water.Id, waterByCitizenId.SearchResults[0].Complaint.Id);

        var waterSearchingRoadsRef = (await _harness.Service.GetInboxAsync(roads.PublicComplaintId, DeptOfficerPrincipal(DeptWater))).Value!;
        Assert.Empty(waterSearchingRoadsRef.SearchResults);

        var verifierSearchingAssignedRef = (await _harness.Service.GetInboxAsync(water.PublicComplaintId, VerifierPrincipal())).Value!;
        Assert.Empty(verifierSearchingAssignedRef.SearchResults);

        var roadsInbox = (await _harness.Service.GetInboxAsync("Ahmed", DeptOfficerPrincipal(DeptRoads))).Value!;
        Assert.Single(roadsInbox.SearchResults);
        Assert.Equal(roads.Id, roadsInbox.SearchResults[0].Complaint.Id);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Inbox_CitizenNeverGetsCredentialSearchResults_AndStartableCasesAreOwnOnly()
    {
        var alice = new TestCitizen("cit_alice", "Alice Citizen", "alice@example.com");
        var bob = new TestCitizen("cit_bob", "Bob Citizen", "bob@example.com");

        var aliceCase = await InsertComplaintAsync(alice, ComplaintStatus.Submitted);
        var aliceSecondCase = await InsertComplaintAsync(alice, ComplaintStatus.UnderVerification);
        await InsertComplaintAsync(bob, ComplaintStatus.Submitted, title: "Bob private complaint");

        var result = await _harness.Service.GetInboxAsync("bob@example.com", CitizenPrincipal(alice));
        Assert.True(result.Success);
        Assert.False(result.Value!.HasSearched);
        Assert.Empty(result.Value.SearchResults);
        Assert.Equal(2, result.Value.StartableCases.Count);
        Assert.Contains(result.Value.StartableCases, item => item.Complaint.Id == aliceCase.Id);
        Assert.Contains(result.Value.StartableCases, item => item.Complaint.Id == aliceSecondCase.Id);

        var started = await _harness.Service.GetOrCreateConversationAsync(aliceCase.Id, CitizenPrincipal(alice));
        Assert.True(started.Success);

        var afterStart = (await _harness.Service.GetInboxAsync(null, CitizenPrincipal(alice))).Value!;
        Assert.Single(afterStart.Conversations);
        Assert.Equal(aliceCase.Id, afterStart.Conversations[0].Complaint.Id);
        Assert.Single(afterStart.StartableCases);
        Assert.Equal(aliceSecondCase.Id, afterStart.StartableCases[0].Complaint.Id);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Inbox_StaffSearch_ValidatesQueryAndEscapesRegexMetacharacters()
    {
        var citizen = new TestCitizen("cit_regex", "Regex Citizen", "regex@example.com");
        await InsertComplaintAsync(citizen, ComplaintStatus.Submitted);

        var shortQuery = (await _harness.Service.GetInboxAsync("a", VerifierPrincipal())).Value!;
        Assert.True(shortQuery.HasSearched);
        Assert.Contains("at least 2", shortQuery.SearchError);
        Assert.Empty(shortQuery.SearchResults);

        var longQuery = (await _harness.Service.GetInboxAsync(new string('a', 121), VerifierPrincipal())).Value!;
        Assert.Contains("too long", longQuery.SearchError);
        Assert.Empty(longQuery.SearchResults);

        var regexInjection = (await _harness.Service.GetInboxAsync(".*", VerifierPrincipal())).Value!;
        Assert.Null(regexInjection.SearchError);
        Assert.Empty(regexInjection.SearchResults);
    }

    // =========================================================================
    // Conversation creation, uniqueness and access control
    // =========================================================================

    [Fact]
    [Trait("Category", "Integration")]
    public async Task GetOrCreateConversation_IsIdempotent_ScopedAndConcurrencySafe()
    {
        var citizen = new TestCitizen("cit_owner", "Owner Citizen", "owner@example.com");
        var otherCitizen = new TestCitizen("cit_other", "Other Citizen", "other@example.com");
        var triage = await InsertComplaintAsync(citizen, ComplaintStatus.Submitted);
        var water = await InsertComplaintAsync(citizen, ComplaintStatus.InProgress, DeptWater);

        var citizenStart = await _harness.Service.GetOrCreateConversationAsync(triage.PublicComplaintId, CitizenPrincipal(citizen));
        Assert.True(citizenStart.Success, citizenStart.ErrorMessage);
        var conversationId = citizenStart.Value!.Conversation.Id;

        var verifierStart = await _harness.Service.GetOrCreateConversationAsync(triage.Id, VerifierPrincipal());
        Assert.True(verifierStart.Success, verifierStart.ErrorMessage);
        Assert.Equal(conversationId, verifierStart.Value!.Conversation.Id);
        Assert.Equal(1, await _harness.Context.ChatConversations.CountDocumentsAsync(c => c.ComplaintId == triage.Id));

        var otherCitizenStart = await _harness.Service.GetOrCreateConversationAsync(triage.Id, CitizenPrincipal(otherCitizen));
        Assert.False(otherCitizenStart.Success);
        Assert.Contains("Unauthorized", otherCitizenStart.ErrorMessage);

        var waterOfficerOnTriage = await _harness.Service.GetOrCreateConversationAsync(triage.Id, DeptOfficerPrincipal(DeptWater));
        Assert.False(waterOfficerOnTriage.Success);
        Assert.Contains("Unauthorized", waterOfficerOnTriage.ErrorMessage);

        var verifierOnAssigned = await _harness.Service.GetOrCreateConversationAsync(water.Id, VerifierPrincipal());
        Assert.False(verifierOnAssigned.Success);
        Assert.Contains("Unauthorized", verifierOnAssigned.ErrorMessage);

        var roadsOfficerOnWater = await _harness.Service.GetOrCreateConversationAsync(water.Id, DeptOfficerPrincipal(DeptRoads));
        Assert.False(roadsOfficerOnWater.Success);
        Assert.Contains("Unauthorized", roadsOfficerOnWater.ErrorMessage);

        var waterOfficerOnWater = await _harness.Service.GetOrCreateConversationAsync(water.Id, DeptOfficerPrincipal(DeptWater));
        Assert.True(waterOfficerOnWater.Success, waterOfficerOnWater.ErrorMessage);

        var unsupportedRoles = new[]
        {
            CreatePrincipal("supervisor_1", "Supervisor", UserRole.Supervisor),
            CreatePrincipal("admin_1", "Administrator", UserRole.Administrator),
            CreatePrincipal("no_dept", "Officer Without Department", UserRole.DepartmentOfficer)
        };
        foreach (var principal in unsupportedRoles)
        {
            var denied = await _harness.Service.GetOrCreateConversationAsync(water.Id, principal);
            Assert.False(denied.Success);
            Assert.Contains("Unauthorized", denied.ErrorMessage);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ConcurrentStart_ProducesSingleConversation_AndUniqueIndexExists()
    {
        var citizen = new TestCitizen("cit_race", "Race Citizen", "race@example.com");
        var complaint = await InsertComplaintAsync(citizen, ComplaintStatus.Submitted);

        var indexNames = (await (await _harness.Context.ChatConversations.Indexes.ListAsync()).ToListAsync())
            .Select(doc => doc["name"].AsString)
            .ToList();
        Assert.Contains("ux_chat_conversations_complaint", indexNames);

        var startTasks = new[]
        {
            _harness.Service.GetOrCreateConversationAsync(complaint.Id, CitizenPrincipal(citizen)),
            _harness.Service.GetOrCreateConversationAsync(complaint.Id, VerifierPrincipal())
        };
        var results = await Task.WhenAll(startTasks);

        Assert.All(results, result => Assert.True(result.Success, result.ErrorMessage));
        Assert.Equal(results[0].Value!.Conversation.Id, results[1].Value!.Conversation.Id);
        Assert.Equal(1, await _harness.Context.ChatConversations.CountDocumentsAsync(c => c.ComplaintId == complaint.Id));
    }

    // =========================================================================
    // Messaging, evidence and protected download
    // =========================================================================

    [Fact]
    [Trait("Category", "Integration")]
    public async Task SendMessage_PersistsTrimmedTextAndEvidence_WithAuthorizedDownload()
    {
        var citizen = new TestCitizen("cit_evidence", "Esha Evidence", "esha@example.com");
        var otherCitizen = new TestCitizen("cit_unrelated", "Una Related", "una@example.com");
        var complaint = await InsertComplaintAsync(citizen, ComplaintStatus.InProgress, DeptWater);
        var officer = DeptOfficerPrincipal(DeptWater);

        var thread = await _harness.Service.GetOrCreateConversationAsync(complaint.Id, officer);
        Assert.True(thread.Success, thread.ErrorMessage);
        var conversationId = thread.Value!.Conversation.Id;

        var sendResult = await _harness.Service.SendMessageAsync(
            conversationId,
            "  Please review the attached receipt.  ",
            new[] { CreateFormFile("../../receipt.pdf", ValidPdfBytes, "text/plain") },
            officer);

        Assert.True(sendResult.Success, sendResult.ErrorMessage);
        var bundle = sendResult.Value!;
        Assert.Equal("Please review the attached receipt.", bundle.Message.Body);
        Assert.Equal(officer.FindFirstValue(ClaimTypes.NameIdentifier), bundle.Message.SenderUserId);
        Assert.Equal("Dana Water", bundle.Message.SenderName);
        Assert.Equal(UserRole.DepartmentOfficer, bundle.Message.SenderRole);
        Assert.Single(bundle.Attachments);

        var attachment = bundle.Attachments[0];
        Assert.Equal("receipt.pdf", attachment.OriginalFileName);
        Assert.Equal("application/pdf", attachment.ContentType);
        Assert.Equal(".pdf", attachment.FileExtension);
        Assert.Equal(ValidPdfBytes.Length, attachment.FileSizeBytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(ValidPdfBytes)).ToLowerInvariant(), attachment.Sha256Hash);
        Assert.StartsWith(complaint.Id + "/", attachment.RelativeStoragePath);
        Assert.DoesNotContain("..", attachment.RelativeStoragePath);
        Assert.True(_harness.Storage.FileExists(attachment.RelativeStoragePath));
        Assert.DoesNotContain("wwwroot", _harness.Storage.ResolvedRootPath, StringComparison.OrdinalIgnoreCase);

        var storedConversation = await _harness.Context.ChatConversations.Find(c => c.Id == conversationId).FirstAsync();
        Assert.Equal("Please review the attached receipt.", storedConversation.LastMessagePreview);
        Assert.Equal(UserRole.DepartmentOfficer, storedConversation.LastMessageSenderRole);
        Assert.NotNull(storedConversation.LastMessageAtUtc);

        var citizenThread = await _harness.Service.GetConversationAsync(conversationId, CitizenPrincipal(citizen));
        Assert.True(citizenThread.Success, citizenThread.ErrorMessage);
        Assert.Single(citizenThread.Value!.Messages);
        Assert.Single(citizenThread.Value.Messages[0].Attachments);
        Assert.Equal(attachment.Id, citizenThread.Value.Messages[0].Attachments[0].Id);

        var citizenDownload = await _harness.Service.GetAuthorizedAttachmentDownloadAsync(attachment.Id, CitizenPrincipal(citizen));
        Assert.True(citizenDownload.Success, citizenDownload.ErrorMessage);
        Assert.Equal("application/pdf", citizenDownload.ContentType);
        Assert.Equal("receipt.pdf", citizenDownload.DownloadFileName);
        using (var stream = citizenDownload.FileStream!)
        using (var memory = new MemoryStream())
        {
            await stream.CopyToAsync(memory);
            Assert.Equal(ValidPdfBytes, memory.ToArray());
        }

        var officerDownload = await _harness.Service.GetAuthorizedAttachmentDownloadAsync(attachment.Id, officer);
        Assert.True(officerDownload.Success);
        officerDownload.FileStream!.Dispose();

        var unrelatedCitizenDownload = await _harness.Service.GetAuthorizedAttachmentDownloadAsync(attachment.Id, CitizenPrincipal(otherCitizen));
        Assert.False(unrelatedCitizenDownload.Success);
        Assert.Equal(StatusCodes.Status403Forbidden, unrelatedCitizenDownload.StatusCode);

        var roadsDownload = await _harness.Service.GetAuthorizedAttachmentDownloadAsync(attachment.Id, DeptOfficerPrincipal(DeptRoads));
        Assert.False(roadsDownload.Success);
        Assert.Equal(StatusCodes.Status403Forbidden, roadsDownload.StatusCode);

        var verifierDownload = await _harness.Service.GetAuthorizedAttachmentDownloadAsync(attachment.Id, VerifierPrincipal());
        Assert.False(verifierDownload.Success);
        Assert.Equal(StatusCodes.Status403Forbidden, verifierDownload.StatusCode);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task SendMessage_FileOnlyMessage_ProducesPreviewAndAllowsPolling()
    {
        var citizen = new TestCitizen("cit_fileonly", "Faisal Files", "faisal@example.com");
        var complaint = await InsertComplaintAsync(citizen, ComplaintStatus.InProgress, DeptWater);
        var officer = DeptOfficerPrincipal(DeptWater);
        var thread = (await _harness.Service.GetOrCreateConversationAsync(complaint.Id, officer)).Value!;

        var send = await _harness.Service.SendMessageAsync(
            thread.Conversation.Id,
            "   ",
            new[] { CreateFormFile("photo.PNG", ValidPngBytes, "application/octet-stream") },
            officer);

        Assert.True(send.Success, send.ErrorMessage);
        Assert.Equal(string.Empty, send.Value!.Message.Body);
        Assert.Single(send.Value.Attachments);
        Assert.Equal("image/png", send.Value.Attachments[0].ContentType);
        Assert.Equal(".png", send.Value.Attachments[0].FileExtension);
        Assert.Equal("photo.PNG", send.Value.Attachments[0].OriginalFileName);

        var storedConversation = await _harness.Context.ChatConversations.Find(c => c.Id == thread.Conversation.Id).FirstAsync();
        Assert.Equal("Shared 1 evidence file.", storedConversation.LastMessagePreview);

        var polled = await _harness.Service.GetMessagesAfterAsync(thread.Conversation.Id, null, CitizenPrincipal(citizen));
        Assert.True(polled.Success, polled.ErrorMessage);
        Assert.Single(polled.Value!);
        Assert.Single(polled.Value![0].Attachments);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task SendMessage_RejectsEmptyLongAndUnsafeUploads_WithoutPersistingAnything()
    {
        var citizen = new TestCitizen("cit_validation", "Val Idation", "val@example.com");
        var complaint = await InsertComplaintAsync(citizen, ComplaintStatus.InProgress, DeptWater);
        var officer = DeptOfficerPrincipal(DeptWater);
        var conversationId = (await _harness.Service.GetOrCreateConversationAsync(complaint.Id, officer)).Value!.Conversation.Id;

        var emptyResult = await _harness.Service.SendMessageAsync(conversationId, "   ", null, officer);
        Assert.False(emptyResult.Success);
        Assert.Contains("Write a message", emptyResult.ErrorMessage);

        var longResult = await _harness.Service.SendMessageAsync(conversationId, new string('x', ChatService.MaxMessageLength + 1), null, officer);
        Assert.False(longResult.Success);
        Assert.Contains("at most 2000", longResult.ErrorMessage);

        var spoofedResult = await _harness.Service.SendMessageAsync(
            conversationId,
            "spoofed",
            new[] { CreateFormFile("fake.jpg", Encoding.UTF8.GetBytes("<html>not an image</html>"), "image/jpeg") },
            officer);
        Assert.False(spoofedResult.Success);
        Assert.Contains("signature", spoofedResult.ErrorMessage);

        var disallowedExtension = await _harness.Service.SendMessageAsync(
            conversationId,
            "bad extension",
            new[] { CreateFormFile("payload.exe", Encoding.UTF8.GetBytes("MZ"), "application/octet-stream") },
            officer);
        Assert.False(disallowedExtension.Success);
        Assert.Contains("not allowed", disallowedExtension.ErrorMessage);

        var emptyFile = await _harness.Service.SendMessageAsync(
            conversationId,
            "empty file",
            new[] { CreateFormFile("empty.jpg", Array.Empty<byte>(), "image/jpeg") },
            officer);
        Assert.False(emptyFile.Success);
        Assert.Contains("Empty files", emptyFile.ErrorMessage);

        var oversized = new FormFile(Stream.Null, 0, _harness.Settings.MaxFileSizeBytes + 1, "files", "huge.jpg");
        var oversizedResult = await _harness.Service.SendMessageAsync(conversationId, "too big", new[] { oversized }, officer);
        Assert.False(oversizedResult.Success);
        Assert.Contains("maximum allowed size", oversizedResult.ErrorMessage);

        var sixFiles = Enumerable.Range(1, 6)
            .Select(i => CreateFormFile($"photo_{i}.jpg", ValidJpegBytes, "image/jpeg"))
            .ToArray();
        var tooManyFiles = await _harness.Service.SendMessageAsync(conversationId, "six files", sixFiles, officer);
        Assert.False(tooManyFiles.Success);
        Assert.Contains("at most 5", tooManyFiles.ErrorMessage);

        Assert.Equal(0, await _harness.Context.ChatMessages.CountDocumentsAsync(m => m.ConversationId == conversationId));
        Assert.Equal(0, await _harness.Context.ChatAttachments.CountDocumentsAsync(a => a.ConversationId == conversationId));
        var storedFiles = Directory.Exists(_harness.EvidenceRoot)
            ? Directory.GetFiles(_harness.EvidenceRoot, "*", SearchOption.AllDirectories)
            : Array.Empty<string>();
        Assert.Empty(storedFiles);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ProtectedFileValidation_AcceptsSupportedSignatures_AndSanitizesFileNames()
    {
        var jpeg = ProtectedFileValidation.ValidateSingleFile(CreateFormFile("C:\\fakepath\\photo.JPG", ValidJpegBytes, "image/jpeg"), 10 * 1024 * 1024);
        Assert.True(jpeg.Success, jpeg.ErrorMessage);
        Assert.Equal("photo.JPG", jpeg.Value.SanitizedName);
        Assert.Equal(".jpg", jpeg.Value.NormalizedExt);
        Assert.Equal("image/jpeg", jpeg.Value.VerifiedMime);

        var png = ProtectedFileValidation.ValidateSingleFile(CreateFormFile("scan.png", ValidPngBytes, "image/png"), 10 * 1024 * 1024);
        Assert.True(png.Success, png.ErrorMessage);
        Assert.Equal("image/png", png.Value.VerifiedMime);

        var webpBytes = Encoding.ASCII.GetBytes("RIFF1234WEBP");
        var webp = ProtectedFileValidation.ValidateSingleFile(CreateFormFile("clip.webp", webpBytes, "image/webp"), 10 * 1024 * 1024);
        Assert.True(webp.Success, webp.ErrorMessage);
        Assert.Equal("image/webp", webp.Value.VerifiedMime);

        var pdf = ProtectedFileValidation.ValidateSingleFile(CreateFormFile("doc.pdf", ValidPdfBytes, "application/pdf"), 10 * 1024 * 1024);
        Assert.True(pdf.Success, pdf.ErrorMessage);
        Assert.Equal("application/pdf", pdf.Value.VerifiedMime);

        Assert.Equal("receipt.pdf", ProtectedFileValidation.SanitizeDisplayFileName("../../receipt.pdf"));
        Assert.Equal("evidence", ProtectedFileValidation.SanitizeDisplayFileName("   "));
    }

    // =========================================================================
    // Polling, read state and lifecycle changes
    // =========================================================================

    [Fact]
    [Trait("Category", "Integration")]
    public async Task PollingAndUnreadCounts_UpdateWhenEachSideReadsMessages()
    {
        var citizen = new TestCitizen("cit_poll", "Pia Poll", "pia@example.com");
        var complaint = await InsertComplaintAsync(citizen, ComplaintStatus.InProgress, DeptWater);
        var officer = DeptOfficerPrincipal(DeptWater);
        var conversationId = (await _harness.Service.GetOrCreateConversationAsync(complaint.Id, officer)).Value!.Conversation.Id;

        var first = await SendTextAsync(_harness.Service, conversationId, CitizenPrincipal(citizen), "First question");
        var second = await SendTextAsync(_harness.Service, conversationId, CitizenPrincipal(citizen), "Second question");

        var officerInboxBefore = (await _harness.Service.GetInboxAsync(null, officer)).Value!;
        Assert.Equal(2, officerInboxBefore.Conversations.Single().UnreadCount);

        var officerPoll = await _harness.Service.GetMessagesAfterAsync(conversationId, null, officer);
        Assert.True(officerPoll.Success, officerPoll.ErrorMessage);
        Assert.Equal(2, officerPoll.Value!.Count);
        Assert.Equal(first.Message.Id, officerPoll.Value[0].Message.Id);
        Assert.Equal(second.Message.Id, officerPoll.Value[1].Message.Id);

        var officerInboxAfter = (await _harness.Service.GetInboxAsync(null, officer)).Value!;
        Assert.Equal(0, officerInboxAfter.Conversations.Single().UnreadCount);

        var reply = await SendTextAsync(_harness.Service, conversationId, officer, "We are checking this now.");

        var citizenInboxBefore = (await _harness.Service.GetInboxAsync(null, CitizenPrincipal(citizen))).Value!;
        Assert.Equal(1, citizenInboxBefore.Conversations.Single().UnreadCount);

        var citizenPoll = await _harness.Service.GetMessagesAfterAsync(conversationId, second.Message.Id, CitizenPrincipal(citizen));
        Assert.True(citizenPoll.Success, citizenPoll.ErrorMessage);
        Assert.Single(citizenPoll.Value!);
        Assert.Equal(reply.Message.Id, citizenPoll.Value![0].Message.Id);

        var citizenInboxAfter = (await _harness.Service.GetInboxAsync(null, CitizenPrincipal(citizen))).Value!;
        Assert.Equal(0, citizenInboxAfter.Conversations.Single().UnreadCount);

        var emptyPoll = await _harness.Service.GetMessagesAfterAsync(conversationId, reply.Message.Id, CitizenPrincipal(citizen));
        Assert.True(emptyPoll.Success);
        Assert.Empty(emptyPoll.Value!);

        var invalidCursor = await _harness.Service.GetMessagesAfterAsync(conversationId, "not-an-object-id", CitizenPrincipal(citizen));
        Assert.False(invalidCursor.Success);
        Assert.Contains("Invalid message cursor", invalidCursor.ErrorMessage);

        var crossDepartmentPoll = await _harness.Service.GetMessagesAfterAsync(conversationId, null, DeptOfficerPrincipal(DeptRoads));
        Assert.False(crossDepartmentPoll.Success);
        Assert.Contains("Unauthorized", crossDepartmentPoll.ErrorMessage);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task VerificationOfficer_CanChatDuringTriage_ButLosesAccessAfterAssignment()
    {
        var citizen = new TestCitizen("cit_triage", "Tariq Triage", "tariq@example.com");
        var complaint = await InsertComplaintAsync(citizen, ComplaintStatus.UnderVerification);
        var verifier = VerifierPrincipal();

        var start = await _harness.Service.GetOrCreateConversationAsync(complaint.Id, verifier);
        Assert.True(start.Success, start.ErrorMessage);
        var conversationId = start.Value!.Conversation.Id;

        var send = await _harness.Service.SendMessageAsync(
            conversationId,
            "Please upload a closer photo of the damaged pole.",
            new[] { CreateFormFile("notice.jpg", ValidJpegBytes, "image/jpeg") },
            verifier);
        Assert.True(send.Success, send.ErrorMessage);
        var attachmentId = send.Value!.Attachments[0].Id;

        var citizenDownload = await _harness.Service.GetAuthorizedAttachmentDownloadAsync(attachmentId, CitizenPrincipal(citizen));
        Assert.True(citizenDownload.Success, citizenDownload.ErrorMessage);
        citizenDownload.FileStream!.Dispose();

        await _harness.Service.GetOrCreateConversationAsync(complaint.Id, DeptOfficerPrincipal(DeptWater));

        // Still allowed while awaiting citizen information.
        var awaitingUpdate = Builders<Complaint>.Update.Set(c => c.Status, ComplaintStatus.AwaitingCitizenInformation);
        await _harness.Context.Complaints.UpdateOneAsync(c => c.Id == complaint.Id, awaitingUpdate);
        var stillAllowed = await _harness.Service.GetConversationAsync(conversationId, verifier);
        Assert.True(stillAllowed.Success, stillAllowed.ErrorMessage);

        var assignmentUpdate = Builders<Complaint>.Update
            .Set(c => c.Status, ComplaintStatus.VerifiedAssigned)
            .Set(c => c.AssignedDepartmentId, DeptWater)
            .Set(c => c.AssignedDepartmentName, "Water & Sanitation");
        await _harness.Context.Complaints.UpdateOneAsync(c => c.Id == complaint.Id, assignmentUpdate);

        var readDenied = await _harness.Service.GetConversationAsync(conversationId, verifier);
        Assert.False(readDenied.Success);
        Assert.Contains("Unauthorized", readDenied.ErrorMessage);

        var sendDenied = await _harness.Service.SendMessageAsync(conversationId, "Should be blocked", null, verifier);
        Assert.False(sendDenied.Success);
        Assert.Contains("Unauthorized", sendDenied.ErrorMessage);

        var pollDenied = await _harness.Service.GetMessagesAfterAsync(conversationId, null, verifier);
        Assert.False(pollDenied.Success);
        Assert.Contains("Unauthorized", pollDenied.ErrorMessage);

        var downloadDenied = await _harness.Service.GetAuthorizedAttachmentDownloadAsync(attachmentId, verifier);
        Assert.False(downloadDenied.Success);
        Assert.Equal(StatusCodes.Status403Forbidden, downloadDenied.StatusCode);

        // The citizen and the newly assigned department can continue the same thread.
        var citizenRead = await _harness.Service.GetConversationAsync(conversationId, CitizenPrincipal(citizen));
        Assert.True(citizenRead.Success, citizenRead.ErrorMessage);

        var waterRead = await _harness.Service.GetConversationAsync(conversationId, DeptOfficerPrincipal(DeptWater));
        Assert.True(waterRead.Success, waterRead.ErrorMessage);
    }

    // =========================================================================
    // Controller and HTTP endpoint behavior
    // =========================================================================

    [Fact]
    [Trait("Category", "Unit")]
    public void ChatController_HasAuthorizationAntiForgeryAndUploadLimitAttributes()
    {
        var controllerType = typeof(ChatController);
        var authorize = controllerType.GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(authorize);
        Assert.Equal("Citizen,VerificationOfficer,DepartmentOfficer", authorize!.Roles);

        var sendMethod = controllerType.GetMethod(nameof(ChatController.Send))!;
        Assert.NotNull(sendMethod.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(sendMethod.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.NotNull(sendMethod.GetCustomAttribute<RequestSizeLimitAttribute>());
        Assert.NotNull(sendMethod.GetCustomAttribute<RequestFormLimitsAttribute>());

        var startMethod = controllerType.GetMethod(nameof(ChatController.Start))!;
        Assert.NotNull(startMethod.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(startMethod.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());

        var messagesMethod = controllerType.GetMethod(nameof(ChatController.Messages))!;
        Assert.NotNull(messagesMethod.GetCustomAttribute<HttpGetAttribute>());

        var attachmentMethod = controllerType.GetMethod(nameof(ChatController.Attachment))!;
        Assert.NotNull(attachmentMethod.GetCustomAttribute<HttpGetAttribute>());

        Assert.NotNull(controllerType.GetCustomAttribute<ResponseCacheAttribute>());
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ChatController_SendAndMessages_ReturnJsonAndMapHttpStatusCodes()
    {
        var citizen = new TestCitizen("cit_controller", "Cora Controller", "cora@example.com");
        var complaint = await InsertComplaintAsync(citizen, ComplaintStatus.InProgress, DeptWater);
        var officerPrincipal = DeptOfficerPrincipal(DeptWater);
        var citizenPrincipal = CitizenPrincipal(citizen);
        var conversationId = (await _harness.Service.GetOrCreateConversationAsync(complaint.Id, officerPrincipal)).Value!.Conversation.Id;

        var officerController = CreateController(user: officerPrincipal);
        officerController.Request.Headers["X-Requested-With"] = "XMLHttpRequest";

        var okResult = await officerController.Send(conversationId, "Hello over fetch", null, CancellationToken.None);
        var okJson = Assert.IsType<JsonResult>(okResult);
        Assert.True(okJson.StatusCode is null or StatusCodes.Status200OK);
        using (var payload = ParseJsonResult(okJson))
        {
            Assert.True(payload.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("Hello over fetch", payload.RootElement.GetProperty("message").GetProperty("body").GetString());
            Assert.True(payload.RootElement.GetProperty("message").GetProperty("isOwnMessage").GetBoolean());
        }

        var emptyResult = await officerController.Send(conversationId, "  ", null, CancellationToken.None);
        var emptyJson = Assert.IsType<JsonResult>(emptyResult);
        Assert.Equal(StatusCodes.Status400BadRequest, emptyJson.StatusCode);
        using (var payload = ParseJsonResult(emptyJson))
        {
            Assert.False(payload.RootElement.GetProperty("success").GetBoolean());
            Assert.Contains("Write a message", payload.RootElement.GetProperty("error").GetString());
        }

        var roadsController = CreateController(user: DeptOfficerPrincipal(DeptRoads));
        roadsController.Request.Headers["X-Requested-With"] = "XMLHttpRequest";
        var deniedResult = await roadsController.Send(conversationId, "Cross department attempt", null, CancellationToken.None);
        var deniedJson = Assert.IsType<JsonResult>(deniedResult);
        Assert.Equal(StatusCodes.Status403Forbidden, deniedJson.StatusCode);

        var deniedPoll = await roadsController.Messages(conversationId, null, CancellationToken.None);
        var deniedPollJson = Assert.IsType<JsonResult>(deniedPoll);
        Assert.Equal(StatusCodes.Status403Forbidden, deniedPollJson.StatusCode);

        var citizenController = CreateController(user: citizenPrincipal);
        citizenController.Request.Headers["X-Requested-With"] = "XMLHttpRequest";
        var pollResult = await citizenController.Messages(conversationId, null, CancellationToken.None);
        var pollJson = Assert.IsType<JsonResult>(pollResult);
        using (var payload = ParseJsonResult(pollJson))
        {
            Assert.True(payload.RootElement.GetProperty("success").GetBoolean());
            var messages = payload.RootElement.GetProperty("messages");
            Assert.Equal(1, messages.GetArrayLength());
            Assert.False(messages[0].GetProperty("isOwnMessage").GetBoolean());
            Assert.Equal("Dana Water", messages[0].GetProperty("senderName").GetString());
            Assert.Equal("Department Officer", messages[0].GetProperty("senderRoleLabel").GetString());
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ChatController_NonAjaxPost_UsesPrgRedirectWithTempData()
    {
        var citizen = new TestCitizen("cit_prg", "Pam Redirect", "pam@example.com");
        var complaint = await InsertComplaintAsync(citizen, ComplaintStatus.InProgress, DeptWater);
        var officerPrincipal = DeptOfficerPrincipal(DeptWater);
        var conversationId = (await _harness.Service.GetOrCreateConversationAsync(complaint.Id, officerPrincipal)).Value!.Conversation.Id;

        var startController = CreateController(user: CitizenPrincipal(citizen));
        var startResult = await startController.Start(complaint.PublicComplaintId, CancellationToken.None);
        // Already exists, so Start redirects to the existing conversation.
        var startRedirect = Assert.IsType<RedirectToActionResult>(startResult);
        Assert.Equal(nameof(ChatController.Conversation), startRedirect.ActionName);

        var sendController = CreateController(user: officerPrincipal);
        var sendResult = await sendController.Send(conversationId, "Fallback form post", null, CancellationToken.None);
        var sendRedirect = Assert.IsType<RedirectToActionResult>(sendResult);
        Assert.Equal(nameof(ChatController.Conversation), sendRedirect.ActionName);
        Assert.Equal("Message sent.", sendController.TempData["SuccessMessage"]);

        var badController = CreateController(user: DeptOfficerPrincipal(DeptRoads));
        var badResult = await badController.Send(conversationId, "Unauthorized fallback", null, CancellationToken.None);
        Assert.IsType<RedirectToActionResult>(badResult);
        Assert.Contains("Unauthorized", badController.TempData["ErrorMessage"]?.ToString());
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ChatController_AttachmentAndViews_EnforceAuthorizationAndMapModels()
    {
        var citizen = new TestCitizen("cit_views", "Vic Views", "vic@example.com");
        var complaint = await InsertComplaintAsync(citizen, ComplaintStatus.InProgress, DeptWater);
        var officerPrincipal = DeptOfficerPrincipal(DeptWater);
        var citizenPrincipal = CitizenPrincipal(citizen);
        var conversationId = (await _harness.Service.GetOrCreateConversationAsync(complaint.Id, officerPrincipal)).Value!.Conversation.Id;

        var sent = await _harness.Service.SendMessageAsync(
            conversationId,
            "Evidence for the view test",
            new[] { CreateFormFile("evidence.jpg", ValidJpegBytes, "image/jpeg") },
            officerPrincipal);
        Assert.True(sent.Success, sent.ErrorMessage);
        var attachmentId = sent.Value!.Attachments[0].Id;

        var downloadController = CreateController(user: citizenPrincipal);
        var downloadResult = await downloadController.Attachment(attachmentId, CancellationToken.None);
        var fileResult = Assert.IsType<FileStreamResult>(downloadResult);
        Assert.Equal("image/jpeg", fileResult.ContentType);
        Assert.Equal("evidence.jpg", fileResult.FileDownloadName);
        Assert.Equal("nosniff", downloadController.Response.Headers["X-Content-Type-Options"].ToString());
        await fileResult.FileStream.DisposeAsync();

        var forbiddenController = CreateController(user: DeptOfficerPrincipal(DeptRoads));
        var forbiddenResult = await forbiddenController.Attachment(attachmentId, CancellationToken.None);
        Assert.IsType<ForbidResult>(forbiddenResult);

        var missingResult = await downloadController.Attachment(ObjectId.GenerateNewId().ToString(), CancellationToken.None);
        Assert.IsType<NotFoundObjectResult>(missingResult);

        var threadController = CreateController(user: citizenPrincipal);
        var threadView = await threadController.Conversation(conversationId, CancellationToken.None);
        var threadViewResult = Assert.IsType<ViewResult>(threadView);
        var threadModel = Assert.IsType<ChatConversationViewModel>(threadViewResult.Model);
        Assert.Equal(complaint.PublicComplaintId, threadModel.PublicComplaintId);
        Assert.NotNull(threadModel.CaseDetailsUrl);
        Assert.Contains("/Citizen/Details", threadModel.CaseDetailsUrl);
        Assert.False(threadModel.ViewerIsStaff);
        Assert.Single(threadModel.Messages);
        Assert.Single(threadModel.Messages[0].Attachments);
        Assert.Contains("/Chat/Attachment/", threadModel.Messages[0].Attachments[0].DownloadUrl);

        var officerThreadController = CreateController(user: officerPrincipal);
        var officerThreadView = await officerThreadController.Conversation(conversationId, CancellationToken.None);
        var officerThreadModel = Assert.IsType<ChatConversationViewModel>(Assert.IsType<ViewResult>(officerThreadView).Model);
        Assert.True(officerThreadModel.ViewerIsStaff);
        Assert.Contains("Citizen:", officerThreadModel.CounterpartyLine);

        var deniedController = CreateController(user: DeptOfficerPrincipal(DeptRoads));
        var deniedView = await deniedController.Conversation(conversationId, CancellationToken.None);
        var deniedRedirect = Assert.IsType<RedirectToActionResult>(deniedView);
        Assert.Equal(nameof(ChatController.Index), deniedRedirect.ActionName);
        Assert.Contains("Unauthorized", deniedController.TempData["ErrorMessage"]?.ToString());

        var inboxController = CreateController(user: officerPrincipal);
        var inboxView = await inboxController.Index(null, CancellationToken.None);
        var inboxModel = Assert.IsType<ChatIndexViewModel>(Assert.IsType<ViewResult>(inboxView).Model);
        Assert.True(inboxModel.IsStaff);
        Assert.Single(inboxModel.Conversations);
        Assert.Equal(0, inboxModel.Conversations[0].UnreadCount);
    }
}

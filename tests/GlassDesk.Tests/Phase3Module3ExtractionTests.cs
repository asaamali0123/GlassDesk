using System.Net;
using System.Text.Json;
using GlassDesk.Web.Controllers;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Services.Implementations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace GlassDesk.Tests;

public class Phase3Module3ExtractionTests
{
    private const string TestConfiguredKey = "sample_test_key_placeholder_32chars_len";
    private const string WrongKey = "incorrect_sample_key_placeholder_val";

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }

    private static (
        InternalAnalyticsController Controller,
        AnalyticsExtractionService Service,
        GlassDeskDbContext Context,
        CapturingLogger<InternalAnalyticsController> Logger) CreateController(
        string configuredKey,
        string remoteIp = "127.0.0.1")
    {
        var mongoSettings = Options.Create(new MongoDbSettings
        {
            ConnectionString = "mongodb://localhost:27017",
            DatabaseName = "glassdeskdb"
        });

        var context = new GlassDeskDbContext(mongoSettings);
        var loggerFactory = LoggerFactory.Create(b => { });
        var slaService = new SlaService(context, loggerFactory.CreateLogger<SlaService>());
        var extractionService = new AnalyticsExtractionService(context, slaService);

        var options = Options.Create(new IdsExtractionSettings
        {
            ServiceApiKey = configuredKey
        });

        var controllerLogger = new CapturingLogger<InternalAnalyticsController>();
        var controller = new InternalAnalyticsController(
            extractionService,
            options,
            controllerLogger,
            new MemoryCache(new MemoryCacheOptions()));

        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = httpContext
        };

        return (controller, extractionService, context, controllerLogger);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyticsExtract_UnconfiguredOrWhitespaceKey_ShouldFailClosedWith503()
    {
        foreach (var serverKey in new[] { string.Empty, "   \t  " })
        {
            var (controller, _, _, logger) = CreateController(serverKey);
            controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] = TestConfiguredKey;

            var result = await controller.Extract();
            var statusResult = Assert.IsType<ObjectResult>(result);

            Assert.Equal(StatusCodes.Status503ServiceUnavailable, statusResult.StatusCode);
            Assert.All(logger.Messages, m => Assert.DoesNotContain(TestConfiguredKey, m));
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyticsExtract_MissingWhitespaceDuplicateOrInvalidHeader_ShouldReturn401_WithoutLoggingKeys()
    {
        var (controller, _, _, logger) = CreateController(TestConfiguredKey);

        // 1. Missing header
        var missingResult = await controller.Extract();
        Assert.Equal(StatusCodes.Status401Unauthorized, Assert.IsType<UnauthorizedObjectResult>(missingResult).StatusCode);

        // 2. Whitespace header
        controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] = "   ";
        var wsResult = await controller.Extract();
        Assert.Equal(StatusCodes.Status401Unauthorized, Assert.IsType<UnauthorizedObjectResult>(wsResult).StatusCode);

        // 3. Duplicate headers
        controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] =
            new StringValues(new[] { TestConfiguredKey, TestConfiguredKey });
        var dupResult = await controller.Extract();
        Assert.Equal(StatusCodes.Status401Unauthorized, Assert.IsType<UnauthorizedObjectResult>(dupResult).StatusCode);

        // 4. Wrong key
        controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] = WrongKey;
        var wrongResult = await controller.Extract();
        Assert.Equal(StatusCodes.Status401Unauthorized, Assert.IsType<UnauthorizedObjectResult>(wrongResult).StatusCode);

        Assert.NotEmpty(logger.Messages);
        Assert.All(logger.Messages, m =>
        {
            Assert.DoesNotContain(TestConfiguredKey, m);
            Assert.DoesNotContain(WrongKey, m);
        });
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyticsExtract_RepeatedAuthFailures_ShouldRateLimitWith429()
    {
        var (controller, _, _, logger) = CreateController(TestConfiguredKey, "10.10.20.30");
        controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] = WrongKey;

        for (var i = 0; i < InternalAnalyticsController.MaxFailedAuthAttemptsPerWindow; i++)
        {
            var res = await controller.Extract();
            Assert.Equal(StatusCodes.Status401Unauthorized, Assert.IsType<UnauthorizedObjectResult>(res).StatusCode);
        }

        var blockedResult = await controller.Extract();
        var statusResult = Assert.IsType<ObjectResult>(blockedResult);
        Assert.Equal(StatusCodes.Status429TooManyRequests, statusResult.StatusCode);
        Assert.True(controller.Response.Headers.ContainsKey("Retry-After"));
        Assert.All(logger.Messages, m => Assert.DoesNotContain(WrongKey, m));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyticsExtract_ValidKey_ShouldReturn200WithAnonymizedData()
    {
        var (controller, _, context, _) = CreateController(TestConfiguredKey);
        controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] = TestConfiguredKey;

        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        var publicId = PublicIdGenerator.Generate();
        var created = DateTime.UtcNow.AddMinutes(-5);
        var complaint = new Complaint
        {
            PublicComplaintId = publicId,
            CitizenId = "cit_ext_test_99",
            CitizenFullName = "Ahmad Private Citizen",
            CitizenEmail = "ahmad.citizen@example.com",
            Title = "LEAK_SECRET_PIPE_RUPTURE",
            Description = "RAW_CITIZEN_DESCRIPTION_CONTAINING_PHONE_03001234567",
            PriorityReason = "RAW_OFFICER_PRIORITY_JUSTIFICATION",
            ResolutionSummary = "RAW_OFFICER_RESOLUTION_SUMMARY",
            ApproximateArea = "Sector G-10/4",
            Status = ComplaintStatus.InProgress,
            OfficialPriority = PriorityLevel.High,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            HasCitizenFeedback = false,
            CreatedAtUtc = created
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            var result = await controller.Extract(page: 1, pageSize: 500);
            var okResult = Assert.IsType<OkObjectResult>(result);
            Assert.Equal(StatusCodes.Status200OK, okResult.StatusCode);
            Assert.Equal("nosniff", controller.Response.Headers["X-Content-Type-Options"].ToString());

            var dto = Assert.IsType<AnalyticsExtractResponseDto>(okResult.Value);
            Assert.Equal("1.0.0", dto.SchemaVersion);
            Assert.Equal("Full", dto.ExtractionMode);
            Assert.NotNull(dto.SnapshotUpperBoundUtc);
            Assert.NotEmpty(dto.Departments);
            Assert.NotEmpty(dto.Categories);
            Assert.NotNull(dto.ActiveSlaPolicy);

            var allComplaints = await ExtractAllComplaintsAsync(controller);
            var extracted = allComplaints.FirstOrDefault(c => c.PublicComplaintId == publicId);
            Assert.NotNull(extracted);
            Assert.Null(extracted!.CitizenRating);
            Assert.False(extracted.HasCitizenFeedback);
            Assert.Equal("Sector G-10/4", extracted.ApproximateArea);

            var json = JsonSerializer.Serialize(extracted);
            Assert.DoesNotContain("LEAK_SECRET_PIPE_RUPTURE", json);
            Assert.DoesNotContain("RAW_CITIZEN_DESCRIPTION", json);
            Assert.DoesNotContain("RAW_OFFICER_PRIORITY_JUSTIFICATION", json);
            Assert.DoesNotContain("RAW_OFFICER_RESOLUTION_SUMMARY", json);
            Assert.DoesNotContain("ahmad.citizen@example.com", json);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyticsExtract_PrivacyVerification_MustNeverExposeTitlePiiFreeTextOrInternalNotes()
    {
        var (controller, _, context, _) = CreateController(TestConfiguredKey);
        controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] = TestConfiguredKey;

        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        const string sensitiveName = "PRIVATE_CITIZEN_FULLNAME_TARIQ";
        const string sensitiveEmail = "tariq.private.secret@example.com";
        const string sensitiveTitle = "PRIVATE_TITLE_DO_NOT_EXTRACT";
        const string sensitiveDescription = "SENSITIVE_DESCRIPTION_HOUSE_12_STREET_3";
        const string sensitiveInternalNote = "SENSITIVE_INTERNAL_STAFF_NOTE_REF_441";
        const string sensitiveEvidenceName = "secret_contractor_invoice_441.pdf";
        const string sensitiveComment = "PRIVATE_CITIZEN_FEEDBACK_COMMENT_SECRET";
        const string sensitivePriorityReason = "SENSITIVE_PRIORITY_REASON_99";
        const string sensitiveResolutionSummary = "SENSITIVE_RESOLUTION_SUMMARY_88";
        const string sensitiveDisputeReason = "SENSITIVE_DISPUTE_REASON_77";
        const string sensitiveReopenReason = "SENSITIVE_REOPEN_REASON_66";
        const string sensitiveActionReason = "SENSITIVE_ACTION_REASON_55";
        const string sensitivePublicSummary = "SENSITIVE_PUBLIC_SUMMARY_44";

        var publicId = PublicIdGenerator.Generate();
        var complaint = new Complaint
        {
            PublicComplaintId = publicId,
            CitizenId = "cit_pii_guard_id",
            CitizenFullName = sensitiveName,
            CitizenEmail = sensitiveEmail,
            Title = sensitiveTitle,
            Description = sensitiveDescription,
            PriorityReason = sensitivePriorityReason,
            ResolutionSummary = sensitiveResolutionSummary,
            DisputeReason = sensitiveDisputeReason,
            ReopenReason = sensitiveReopenReason,
            ApproximateArea = "Sector F-8",
            Status = ComplaintStatus.ResolvedCitizenConfirmed,
            OfficialPriority = PriorityLevel.Critical,
            AssignedDepartmentId = dept.Id,
            AssignedDepartmentName = dept.Name,
            HasCitizenFeedback = true,
            SlaPeriods = new List<SlaPeriodRecord>
            {
                new()
                {
                    PeriodId = "sla_p1",
                    CycleNumber = 1,
                    PeriodType = "Acknowledgment",
                    TriggerAction = "Verification",
                    DepartmentId = dept.Id,
                    DepartmentName = dept.Name,
                    Priority = PriorityLevel.Critical,
                    TargetHours = 2,
                    PolicyVersion = 1,
                    StartedAtUtc = DateTime.UtcNow.AddHours(-3),
                    DeadlineUtc = DateTime.UtcNow.AddHours(-1),
                    CompletedAtUtc = DateTime.UtcNow.AddHours(-2),
                    Outcome = "Met",
                    MetSla = true
                }
            },
            CreatedAtUtc = DateTime.UtcNow.AddHours(-2)
        };
        await context.Complaints.InsertOneAsync(complaint);

        var action = new ComplaintAction
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            ActionType = "Department Acknowledgment",
            ActorId = "officer_secret_id_99",
            ActorName = "Officer Asif Secret",
            ActorRole = UserRole.DepartmentOfficer,
            FromStatus = ComplaintStatus.VerifiedAssigned,
            ToStatus = ComplaintStatus.InProgress,
            Reason = sensitiveActionReason,
            PublicSummary = sensitivePublicSummary,
            InternalNotes = sensitiveInternalNote,
            TimestampUtc = DateTime.UtcNow.AddHours(-1)
        };
        await context.ComplaintActions.InsertOneAsync(action);

        var storedName = $"{Guid.NewGuid():N}.pdf";
        var relativePath = $"storage/{storedName}";
        var evidence = new EvidenceAttachment
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            EvidenceType = EvidenceType.ResolutionEvidence,
            OriginalFileName = sensitiveEvidenceName,
            StoredFileName = storedName,
            RelativeStoragePath = relativePath,
            Caption = "Secret Invoice Caption",
            UploadedByUserId = "officer_secret_id_99",
            UploadedByName = "Officer Asif Secret",
            IsDeleted = false,
            FileSizeBytes = 1024,
            UploadedAtUtc = DateTime.UtcNow
        };
        await context.EvidenceAttachments.InsertOneAsync(evidence);

        var feedback = new ComplaintFeedback
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = complaint.Id,
            PublicComplaintId = complaint.PublicComplaintId,
            CitizenId = complaint.CitizenId,
            Rating = 5,
            Comment = sensitiveComment,
            OutcomeStatusAtFeedback = ComplaintStatus.ResolvedCitizenConfirmed,
            SubmittedAtUtc = DateTime.UtcNow
        };
        await context.ComplaintFeedbacks.InsertOneAsync(feedback);

        try
        {
            var result = await controller.Extract(page: 1, pageSize: 500);
            var okResult = Assert.IsType<OkObjectResult>(result);
            var dto = Assert.IsType<AnalyticsExtractResponseDto>(okResult.Value);

            var jsonString = JsonSerializer.Serialize(dto);

            Assert.DoesNotContain(sensitiveTitle, jsonString);
            Assert.DoesNotContain("\"title\"", jsonString, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(sensitiveName, jsonString);
            Assert.DoesNotContain(sensitiveEmail, jsonString);
            Assert.DoesNotContain("cit_pii_guard_id", jsonString);
            Assert.DoesNotContain(sensitiveDescription, jsonString);
            Assert.DoesNotContain(sensitiveInternalNote, jsonString);
            Assert.DoesNotContain(sensitiveComment, jsonString);
            Assert.DoesNotContain(sensitivePriorityReason, jsonString);
            Assert.DoesNotContain(sensitiveResolutionSummary, jsonString);
            Assert.DoesNotContain(sensitiveDisputeReason, jsonString);
            Assert.DoesNotContain(sensitiveReopenReason, jsonString);
            Assert.DoesNotContain(sensitiveActionReason, jsonString);
            Assert.DoesNotContain(sensitivePublicSummary, jsonString);
            Assert.DoesNotContain("Officer Asif Secret", jsonString);
            Assert.DoesNotContain("officer_secret_id_99", jsonString);
            Assert.DoesNotContain(sensitiveEvidenceName, jsonString);
            Assert.DoesNotContain(storedName, jsonString);
            Assert.DoesNotContain(relativePath, jsonString);
            Assert.DoesNotContain("Secret Invoice Caption", jsonString);

            var allComplaints = await ExtractAllComplaintsAsync(controller);
            var extractedTarget = allComplaints.First(c => c.PublicComplaintId == publicId);
            Assert.Equal(1, extractedTarget.ResolutionEvidenceCount);
            Assert.Equal(5, extractedTarget.CitizenRating);
            Assert.True(extractedTarget.HasCitizenFeedback);
            Assert.Single(extractedTarget.SlaPeriods);
            Assert.Single(extractedTarget.Events);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == complaint.Id);
            await context.EvidenceAttachments.DeleteManyAsync(e => e.ComplaintId == complaint.Id);
            await context.ComplaintFeedbacks.DeleteManyAsync(f => f.ComplaintId == complaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyticsExtract_CitizenFeedbackEdgeCases_ShouldReturnNullWhenMissingOrOutOfRange()
    {
        var (controller, _, context, _) = CreateController(TestConfiguredKey);
        controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] = TestConfiguredKey;

        var now = DateTime.UtcNow;
        var cMissing = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            CategoryId = "cat_test",
            ApproximateArea = "Area A",
            HasCitizenFeedback = true,
            CreatedAtUtc = now.AddMinutes(-10)
        };
        var cOutOfRange = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            CategoryId = "cat_test",
            ApproximateArea = "Area B",
            HasCitizenFeedback = true,
            CreatedAtUtc = now.AddMinutes(-9)
        };
        var cValid = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            CategoryId = "cat_test",
            ApproximateArea = "Area C",
            HasCitizenFeedback = true,
            CreatedAtUtc = now.AddMinutes(-8)
        };
        var cNoFeedback = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            CategoryId = "cat_test",
            ApproximateArea = "Area D",
            HasCitizenFeedback = false,
            CreatedAtUtc = now.AddMinutes(-7)
        };

        await context.Complaints.InsertManyAsync(new[] { cMissing, cOutOfRange, cValid, cNoFeedback });
        await context.ComplaintFeedbacks.InsertManyAsync(new[]
        {
            new ComplaintFeedback
            {
                Id = ObjectId.GenerateNewId().ToString(),
                ComplaintId = cOutOfRange.Id,
                PublicComplaintId = cOutOfRange.PublicComplaintId,
                CitizenId = "cit_1",
                Rating = 9,
                SubmittedAtUtc = now
            },
            new ComplaintFeedback
            {
                Id = ObjectId.GenerateNewId().ToString(),
                ComplaintId = cValid.Id,
                PublicComplaintId = cValid.PublicComplaintId,
                CitizenId = "cit_2",
                Rating = 4,
                SubmittedAtUtc = now
            }
        });

        try
        {
            var allComplaints = await ExtractAllComplaintsAsync(controller);

            Assert.Null(allComplaints.First(c => c.PublicComplaintId == cMissing.PublicComplaintId).CitizenRating);
            Assert.Null(allComplaints.First(c => c.PublicComplaintId == cOutOfRange.PublicComplaintId).CitizenRating);
            Assert.Equal(4, allComplaints.First(c => c.PublicComplaintId == cValid.PublicComplaintId).CitizenRating);
            Assert.Null(allComplaints.First(c => c.PublicComplaintId == cNoFeedback.PublicComplaintId).CitizenRating);
        }
        finally
        {
            var ids = new[] { cMissing.Id, cOutOfRange.Id, cValid.Id, cNoFeedback.Id };
            await context.Complaints.DeleteManyAsync(c => ids.Contains(c.Id));
            await context.ComplaintFeedbacks.DeleteManyAsync(f => ids.Contains(f.ComplaintId));
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyticsExtract_EvidenceCounts_ShouldCountByTypeAndExcludeSoftDeleted()
    {
        var (controller, _, context, _) = CreateController(TestConfiguredKey);
        controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] = TestConfiguredKey;

        var complaint = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            CategoryId = "cat_test",
            ApproximateArea = "Area Evidence",
            CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5)
        };
        await context.Complaints.InsertOneAsync(complaint);

        var attachments = new[]
        {
            new EvidenceAttachment { Id = ObjectId.GenerateNewId().ToString(), ComplaintId = complaint.Id, EvidenceType = EvidenceType.CitizenInitial, IsDeleted = false },
            new EvidenceAttachment { Id = ObjectId.GenerateNewId().ToString(), ComplaintId = complaint.Id, EvidenceType = EvidenceType.CitizenFollowUp, IsDeleted = false },
            new EvidenceAttachment { Id = ObjectId.GenerateNewId().ToString(), ComplaintId = complaint.Id, EvidenceType = EvidenceType.DepartmentOperational, IsDeleted = false },
            new EvidenceAttachment { Id = ObjectId.GenerateNewId().ToString(), ComplaintId = complaint.Id, EvidenceType = EvidenceType.ResolutionEvidence, IsDeleted = false },
            new EvidenceAttachment { Id = ObjectId.GenerateNewId().ToString(), ComplaintId = complaint.Id, EvidenceType = EvidenceType.ResolutionEvidence, IsDeleted = true }
        };
        await context.EvidenceAttachments.InsertManyAsync(attachments);

        try
        {
            var allComplaints = await ExtractAllComplaintsAsync(controller);
            var target = allComplaints.First(c => c.PublicComplaintId == complaint.PublicComplaintId);

            Assert.Equal(2, target.CitizenEvidenceCount);
            Assert.Equal(1, target.DepartmentOperationalEvidenceCount);
            Assert.Equal(1, target.ResolutionEvidenceCount);
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
            await context.EvidenceAttachments.DeleteManyAsync(e => e.ComplaintId == complaint.Id);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyticsExtract_PaginationAndCursorBoundaries_ShouldValidateCorrectly()
    {
        var (controller, _, _, _) = CreateController(TestConfiguredKey);
        controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] = TestConfiguredKey;

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsType<BadRequestObjectResult>(await controller.Extract(page: 1, pageSize: 501)).StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsType<BadRequestObjectResult>(await controller.Extract(page: 0, pageSize: 100)).StatusCode);

        var incOffsetResult = await controller.Extract(page: 2, pageSize: 50, updatedSinceUtc: DateTime.UtcNow.AddDays(-1));
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsType<BadRequestObjectResult>(incOffsetResult).StatusCode);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyticsExtract_DeterministicOrdering_ShouldSortByCreatedAtAndPublicId()
    {
        var (controller, _, context, _) = CreateController(TestConfiguredKey);
        controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] = TestConfiguredKey;

        var baseTime = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var c1 = new Complaint { PublicComplaintId = "GD-20261201-AAAA", CategoryId = "cat_test", ApproximateArea = "Area 1", Status = ComplaintStatus.Submitted, CreatedAtUtc = baseTime.AddHours(2) };
        var c2 = new Complaint { PublicComplaintId = "GD-20261201-BBBB", CategoryId = "cat_test", ApproximateArea = "Area 2", Status = ComplaintStatus.Submitted, CreatedAtUtc = baseTime.AddHours(1) };
        var c3 = new Complaint { PublicComplaintId = "GD-20261201-CCCC", CategoryId = "cat_test", ApproximateArea = "Area 3", Status = ComplaintStatus.Submitted, CreatedAtUtc = baseTime.AddHours(1) };

        var inserted = new[] { c1, c2, c3 };
        await context.Complaints.InsertManyAsync(inserted);

        try
        {
            var result = await controller.Extract(page: 1, pageSize: 500);
            var dto = Assert.IsType<AnalyticsExtractResponseDto>(Assert.IsType<OkObjectResult>(result).Value);

            var batch = dto.Complaints
                .Where(c => c.PublicComplaintId == c1.PublicComplaintId ||
                            c.PublicComplaintId == c2.PublicComplaintId ||
                            c.PublicComplaintId == c3.PublicComplaintId)
                .ToList();

            Assert.Equal(3, batch.Count);
            Assert.Equal(c2.PublicComplaintId, batch[0].PublicComplaintId);
            Assert.Equal(c3.PublicComplaintId, batch[1].PublicComplaintId);
            Assert.Equal(c1.PublicComplaintId, batch[2].PublicComplaintId);
        }
        finally
        {
            var ids = inserted.Select(c => c.Id).ToList();
            await context.Complaints.DeleteManyAsync(c => ids.Contains(c.Id));
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyticsExtract_UpdatedSinceUtc_ShouldIncludeNullUpdatedAtWithRecentCreatedAt()
    {
        var (controller, _, context, _) = CreateController(TestConfiguredKey);
        controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] = TestConfiguredKey;

        var threshold = new DateTime(2098, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var upper = threshold.AddDays(5);

        var oldComplaint = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            CategoryId = "cat_test",
            ApproximateArea = "Area Old",
            Status = ComplaintStatus.ClosedNoCitizenResponse,
            CreatedAtUtc = threshold.AddDays(-10),
            UpdatedAtUtc = threshold.AddDays(-5)
        };
        var nullUpdatedRecentCreated = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            CategoryId = "cat_test",
            ApproximateArea = "Area Null Updated Recent",
            Status = ComplaintStatus.Submitted,
            CreatedAtUtc = threshold.AddHours(2),
            UpdatedAtUtc = null
        };
        var newUpdated = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            CategoryId = "cat_test",
            ApproximateArea = "Area New Updated",
            Status = ComplaintStatus.InProgress,
            CreatedAtUtc = threshold.AddDays(-2),
            UpdatedAtUtc = threshold.AddHours(5)
        };

        await context.Complaints.InsertManyAsync(new[] { oldComplaint, nullUpdatedRecentCreated, newUpdated });

        try
        {
            var result = await controller.Extract(
                page: 1,
                pageSize: 100,
                updatedSinceUtc: threshold,
                snapshotUpperBoundUtc: upper);
            var dto = Assert.IsType<AnalyticsExtractResponseDto>(Assert.IsType<OkObjectResult>(result).Value);

            var extractedIds = dto.Complaints.Select(c => c.PublicComplaintId).ToHashSet();
            Assert.Contains(nullUpdatedRecentCreated.PublicComplaintId, extractedIds);
            Assert.Contains(newUpdated.PublicComplaintId, extractedIds);
            Assert.DoesNotContain(oldComplaint.PublicComplaintId, extractedIds);
        }
        finally
        {
            var ids = new[] { oldComplaint.Id, nullUpdatedRecentCreated.Id, newUpdated.Id };
            await context.Complaints.DeleteManyAsync(c => ids.Contains(c.Id));
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyticsExtract_IncrementalKeysetCursor_ShouldPaginateAcrossNullAndNonNullUpdatedAtWithoutSkipping()
    {
        var (controller, _, context, _) = CreateController(TestConfiguredKey);
        controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] = TestConfiguredKey;

        var since = new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var upper = new DateTime(2099, 1, 2, 0, 0, 0, DateTimeKind.Utc);

        var cNull1 = new Complaint { PublicComplaintId = "GD-20990101-A001", CategoryId = "cat_test", ApproximateArea = "A1", CreatedAtUtc = since.AddHours(1), UpdatedAtUtc = null };
        var cNull2 = new Complaint { PublicComplaintId = "GD-20990101-B002", CategoryId = "cat_test", ApproximateArea = "A2", CreatedAtUtc = since.AddHours(2), UpdatedAtUtc = null };
        var cUpd1 = new Complaint { PublicComplaintId = "GD-20990101-C003", CategoryId = "cat_test", ApproximateArea = "A3", CreatedAtUtc = since.AddDays(-3), UpdatedAtUtc = since.AddHours(3) };
        var cUpd2 = new Complaint { PublicComplaintId = "GD-20990101-D004", CategoryId = "cat_test", ApproximateArea = "A4", CreatedAtUtc = since.AddDays(-2), UpdatedAtUtc = since.AddHours(4) };

        await context.Complaints.InsertManyAsync(new[] { cNull1, cNull2, cUpd1, cUpd2 });

        try
        {
            // Page 1 (size 2 -> cNull1, cNull2; NextCursorUpdatedAtUtc == null)
            var p1Res = await controller.Extract(pageSize: 2, updatedSinceUtc: since, snapshotUpperBoundUtc: upper);
            var p1 = Assert.IsType<AnalyticsExtractResponseDto>(Assert.IsType<OkObjectResult>(p1Res).Value);
            Assert.Equal("Incremental", p1.ExtractionMode);
            Assert.True(p1.HasMore);
            Assert.Null(p1.NextCursorUpdatedAtUtc);
            Assert.Equal(cNull2.PublicComplaintId, p1.NextCursorPublicComplaintId);
            Assert.Equal(new[] { cNull1.PublicComplaintId, cNull2.PublicComplaintId }, p1.Complaints.Select(c => c.PublicComplaintId));

            // Concurrent update on cUpd2 AFTER snapshotUpperBoundUtc stays out of current snapshot
            var postSnapUpdate = Builders<Complaint>.Update.Set(c => c.UpdatedAtUtc, upper.AddMinutes(10));
            await context.Complaints.UpdateOneAsync(c => c.Id == cUpd2.Id, postSnapUpdate);

            // Page 2 using keyset cursor (afterUpdatedAtUtc = null, afterPublicComplaintId = cNull2)
            var p2Res = await controller.Extract(
                pageSize: 2,
                updatedSinceUtc: since,
                snapshotUpperBoundUtc: upper,
                afterUpdatedAtUtc: p1.NextCursorUpdatedAtUtc,
                afterPublicComplaintId: p1.NextCursorPublicComplaintId);
            var p2 = Assert.IsType<AnalyticsExtractResponseDto>(Assert.IsType<OkObjectResult>(p2Res).Value);
            Assert.False(p2.HasMore);
            Assert.Equal(new[] { cUpd1.PublicComplaintId }, p2.Complaints.Select(c => c.PublicComplaintId));

            // Next sync captures cUpd2 cleanly
            var nextSyncRes = await controller.Extract(
                pageSize: 10,
                updatedSinceUtc: upper,
                snapshotUpperBoundUtc: upper.AddHours(1));
            var nextSync = Assert.IsType<AnalyticsExtractResponseDto>(Assert.IsType<OkObjectResult>(nextSyncRes).Value);
            Assert.Contains(nextSync.Complaints, c => c.PublicComplaintId == cUpd2.PublicComplaintId);
        }
        finally
        {
            var ids = new[] { cNull1.Id, cNull2.Id, cUpd1.Id, cUpd2.Id };
            await context.Complaints.DeleteManyAsync(c => ids.Contains(c.Id));
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyticsExtract_FullExtractionKeysetCursor_ShouldPaginateWithoutOverlap()
    {
        var (controller, _, context, _) = CreateController(TestConfiguredKey);
        controller.HttpContext.Request.Headers[InternalAnalyticsController.HeaderKeyName] = TestConfiguredKey;

        var baseTime = new DateTime(2097, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        var upper = baseTime.AddHours(5);

        var c1 = new Complaint { PublicComplaintId = "GD-20970501-A001", CategoryId = "cat_test", ApproximateArea = "F1", CreatedAtUtc = baseTime };
        var c2 = new Complaint { PublicComplaintId = "GD-20970501-B002", CategoryId = "cat_test", ApproximateArea = "F2", CreatedAtUtc = baseTime.AddHours(1) };
        var c3 = new Complaint { PublicComplaintId = "GD-20970501-C003", CategoryId = "cat_test", ApproximateArea = "F3", CreatedAtUtc = baseTime.AddHours(2) };

        await context.Complaints.InsertManyAsync(new[] { c1, c2, c3 });

        try
        {
            var p1Res = await controller.Extract(
                pageSize: 2,
                snapshotUpperBoundUtc: upper,
                afterCreatedAtUtc: baseTime.AddMinutes(-1),
                afterPublicComplaintId: "GD-20970501-0000");
            var p1 = Assert.IsType<AnalyticsExtractResponseDto>(Assert.IsType<OkObjectResult>(p1Res).Value);

            Assert.Equal("Full", p1.ExtractionMode);
            Assert.True(p1.HasMore);
            Assert.Equal(new[] { c1.PublicComplaintId, c2.PublicComplaintId }, p1.Complaints.Select(c => c.PublicComplaintId));
            Assert.Equal(c2.CreatedAtUtc, p1.NextCursorCreatedAtUtc);
            Assert.Equal(c2.PublicComplaintId, p1.NextCursorPublicComplaintId);

            var p2Res = await controller.Extract(
                pageSize: 2,
                snapshotUpperBoundUtc: upper,
                afterCreatedAtUtc: p1.NextCursorCreatedAtUtc,
                afterPublicComplaintId: p1.NextCursorPublicComplaintId);
            var p2 = Assert.IsType<AnalyticsExtractResponseDto>(Assert.IsType<OkObjectResult>(p2Res).Value);

            Assert.False(p2.HasMore);
            Assert.Equal(new[] { c3.PublicComplaintId }, p2.Complaints.Select(c => c.PublicComplaintId));
        }
        finally
        {
            var ids = new[] { c1.Id, c2.Id, c3.Id };
            await context.Complaints.DeleteManyAsync(c => ids.Contains(c.Id));
        }
    }

    private static async Task<IReadOnlyList<AnonymizedComplaintExtractDto>> ExtractAllComplaintsAsync(InternalAnalyticsController controller, int pageSize = 500)
    {
        var firstRes = await controller.Extract(page: 1, pageSize: pageSize);
        var firstOk = Assert.IsType<OkObjectResult>(firstRes);
        var firstDto = Assert.IsType<AnalyticsExtractResponseDto>(firstOk.Value);
        var all = firstDto.Complaints.ToList();
        int page = 2;
        bool hasMore = firstDto.HasMore && firstDto.Complaints.Count > 0;
        while (hasMore)
        {
            var res = await controller.Extract(page: page, pageSize: pageSize);
            var ok = Assert.IsType<OkObjectResult>(res);
            var dto = Assert.IsType<AnalyticsExtractResponseDto>(ok.Value);
            all.AddRange(dto.Complaints);
            hasMore = dto.HasMore && dto.Complaints.Count > 0;
            page++;
        }
        return all;
    }
}
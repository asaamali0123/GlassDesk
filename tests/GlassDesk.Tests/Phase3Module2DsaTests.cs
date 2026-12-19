using System.Security.Claims;
using GlassDesk.Web.Controllers;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Models.ViewModels;
using GlassDesk.Web.Services.Dsa;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace GlassDesk.Tests;

public class Phase3Module2DsaTests
{
    private static readonly byte[] ValidJpegBytes =
        { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01 };

    private sealed class TestTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;
        public TestTimeProvider(DateTimeOffset initialUtc) => _utcNow = initialUtc;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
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
        if (!string.IsNullOrEmpty(deptId)) claims.Add(new Claim("DepartmentId", deptId));
        if (!string.IsNullOrEmpty(deptName)) claims.Add(new Claim("DepartmentName", deptName));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }

    private static IFormFile CreateJpegFormFile(string fileName)
    {
        var stream = new MemoryStream(ValidJpegBytes);
        return new FormFile(stream, 0, ValidJpegBytes.Length, "Files", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/jpeg"
        };
    }

    private static (
        PublicComplaintDictionaryCache DictionaryCache,
        PublicLookupService LookupService,
        ComplaintWorkflowService WorkflowService,
        EvidenceService EvidenceService,
        SlaService SlaService,
        ComplaintSimilarityEngine SimilarityEngine,
        GlassDeskDbContext Context,
        TestTimeProvider Clock,
        string TempRoot) CreateFullDsaStack(DateTimeOffset? initialUtc = null)
    {
        var settings = Options.Create(new MongoDbSettings
        {
            ConnectionString = "mongodb://localhost:27017",
            DatabaseName = "glassdeskdb"
        });

        var context = new GlassDeskDbContext(settings);
        var clock = new TestTimeProvider(initialUtc ?? DateTimeOffset.UtcNow);
        var loggerFactory = LoggerFactory.Create(b => { });
        var memCache = new MemoryCache(new MemoryCacheOptions());

        var tempRoot = Path.Combine(Path.GetTempPath(), $"GlassDesk_P3M2_{Guid.NewGuid():N}");
        var storageOptions = Options.Create(new EvidenceStorageSettings
        {
            RootPath = tempRoot,
            MaxFileSizeBytes = 10 * 1024 * 1024,
            MaxFilesPerRequest = 5,
            MaxFilesPerComplaint = 20
        });

        var storage = new LocalProtectedEvidenceStorage(tempRoot);
        var dictionaryCache = new PublicComplaintDictionaryCache(clock);
        var evidenceService = new EvidenceService(context, storage, storageOptions, loggerFactory.CreateLogger<EvidenceService>());
        var auditService = new SystemAuditService(context, clock);
        var notifService = new NotificationService(context, loggerFactory.CreateLogger<NotificationService>());
        var slaService = new SlaService(context, loggerFactory.CreateLogger<SlaService>(), notifService, auditService, clock);
        var lookupService = new PublicLookupService(context, dictionaryCache, memCache, clock);
        var workflowService = new ComplaintWorkflowService(
            context,
            loggerFactory.CreateLogger<ComplaintWorkflowService>(),
            notifService,
            evidenceService,
            dictionaryCache,
            clock,
            slaService);
        var similarityEngine = new ComplaintSimilarityEngine(context, clock);

        return (dictionaryCache, lookupService, workflowService, evidenceService, slaService, similarityEngine, context, clock, tempRoot);
    }

    // =========================================================================
    // 1. CUSTOM BINARY HEAP & PRIORITY QUEUE TESTS
    // =========================================================================

    [Fact]
    [Trait("Category", "Unit")]
    public void CustomBinaryHeap_BasicOperations_MinHeapPropertyAndDeterministicTieBreaks()
    {
        var heap = new CustomBinaryHeap<string, int>();
        Assert.True(heap.IsEmpty);
        Assert.Equal(0, heap.Count);

        heap.Insert("Task C", 3);
        heap.Insert("Task A", 1);
        heap.Insert("Task B", 2);

        Assert.False(heap.IsEmpty);
        Assert.Equal(3, heap.Count);
        Assert.Equal("Task A", heap.Peek());

        Assert.Equal("Task A", heap.ExtractMin());
        Assert.Equal("Task B", heap.ExtractMin());
        Assert.Equal("Task C", heap.ExtractMin());
        Assert.True(heap.IsEmpty);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void CustomBinaryHeap_And_PriorityQueue_EmptyOperations_ShouldThrowInvalidOperationException()
    {
        var heap = new CustomBinaryHeap<string, int>();
        Assert.Throws<InvalidOperationException>(() => heap.Peek());
        Assert.Throws<InvalidOperationException>(() => heap.ExtractMin());

        heap.Insert("OnlyItem", 1);
        Assert.Equal("OnlyItem", heap.ExtractMin());
        Assert.True(heap.IsEmpty);
        Assert.Throws<InvalidOperationException>(() => heap.Peek());
        Assert.Throws<InvalidOperationException>(() => heap.ExtractMin());

        var pq = new ComplaintPriorityQueue();
        Assert.True(pq.IsEmpty);
        Assert.Throws<InvalidOperationException>(() => pq.Peek());
        Assert.Throws<InvalidOperationException>(() => pq.Dequeue());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ComplaintPriorityQueue_StressTest1000Items_ShouldExtractInStrictDeterministicOrder()
    {
        const int itemCount = 1000;
        var rng = new Random(42);
        var baseTime = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        var priorities = new[] { PriorityLevel.Low, PriorityLevel.Normal, PriorityLevel.High, PriorityLevel.Critical };

        var complaints = new List<Complaint>(itemCount);
        for (int i = 0; i < itemCount; i++)
        {
            var priority = priorities[rng.Next(priorities.Length)];
            var status = i % 2 == 0 ? ComplaintStatus.VerifiedAssigned : ComplaintStatus.InProgress;
            var createdAt = baseTime.AddMinutes(rng.Next(0, 500));
            var ackDeadline = baseTime.AddHours(rng.Next(1, 72));
            var resDeadline = baseTime.AddHours(rng.Next(12, 240));

            complaints.Add(new Complaint
            {
                Id = ObjectId.GenerateNewId().ToString(),
                PublicComplaintId = $"GD-20261206-{i:D4}",
                OfficialPriority = priority,
                Status = status,
                CreatedAtUtc = createdAt,
                AckDeadlineUtc = ackDeadline,
                ResolutionSlaDeadlineUtc = resDeadline
            });
        }

        var pq = ComplaintPriorityQueue.FromComplaints(complaints);
        Assert.Equal(itemCount, pq.Count);

        var peeked = pq.Peek();
        var extracted = new List<Complaint>(itemCount);
        while (!pq.IsEmpty)
        {
            extracted.Add(pq.Dequeue());
        }

        Assert.Equal(itemCount, extracted.Count);
        Assert.Same(peeked, extracted[0]);
        Assert.True(pq.IsEmpty);

        for (int i = 1; i < extracted.Count; i++)
        {
            var prevKey = ComplaintPriorityKey.FromComplaint(extracted[i - 1]);
            var currKey = ComplaintPriorityKey.FromComplaint(extracted[i]);
            Assert.True(prevKey.CompareTo(currKey) <= 0,
                $"Heap extraction order violated at index {i}: {extracted[i - 1].PublicComplaintId} vs {extracted[i].PublicComplaintId}");
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ComplaintPriorityQueue_DeterministicOrdering_ShouldEnforceFourTierRules()
    {
        var baseTime = DateTime.UtcNow;
        var c1 = new Complaint
        {
            PublicComplaintId = "GD-20261206-AAAA",
            OfficialPriority = PriorityLevel.Normal,
            CreatedAtUtc = baseTime,
            Status = ComplaintStatus.VerifiedAssigned,
            AckDeadlineUtc = baseTime.AddHours(5)
        };
        var c2 = new Complaint
        {
            PublicComplaintId = "GD-20261206-BBBB",
            OfficialPriority = PriorityLevel.Critical,
            CreatedAtUtc = baseTime.AddHours(2),
            Status = ComplaintStatus.VerifiedAssigned,
            AckDeadlineUtc = baseTime.AddHours(10)
        };
        var c3 = new Complaint
        {
            PublicComplaintId = "GD-20261206-CCCC",
            OfficialPriority = PriorityLevel.Normal,
            CreatedAtUtc = baseTime,
            Status = ComplaintStatus.VerifiedAssigned,
            AckDeadlineUtc = baseTime.AddHours(2)
        };
        var c4 = new Complaint
        {
            PublicComplaintId = "GD-20261206-DDDD",
            OfficialPriority = PriorityLevel.Normal,
            CreatedAtUtc = baseTime.AddMinutes(-30),
            Status = ComplaintStatus.VerifiedAssigned,
            AckDeadlineUtc = baseTime.AddHours(5)
        };
        var c5 = new Complaint
        {
            PublicComplaintId = "GD-20261206-ZZZZ",
            OfficialPriority = PriorityLevel.Normal,
            CreatedAtUtc = baseTime,
            Status = ComplaintStatus.VerifiedAssigned,
            AckDeadlineUtc = baseTime.AddHours(5)
        };

        var pq = ComplaintPriorityQueue.FromComplaints(new[] { c5, c1, c2, c3, c4 });
        var ordered = pq.ToOrderedList();

        Assert.Equal("GD-20261206-BBBB", ordered[0].PublicComplaintId);
        Assert.Equal("GD-20261206-CCCC", ordered[1].PublicComplaintId);
        Assert.Equal("GD-20261206-DDDD", ordered[2].PublicComplaintId);
        Assert.Equal("GD-20261206-AAAA", ordered[3].PublicComplaintId);
        Assert.Equal("GD-20261206-ZZZZ", ordered[4].PublicComplaintId);
        await Task.CompletedTask;
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task DepartmentController_Queue_ShouldEnforceDepartmentIsolationAndExcludeIneligibleComplaints()
    {
        var (_, _, workflowService, _, _, _, context, _, tempRoot) = CreateFullDsaStack();
        var depts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(depts.Count >= 2);
        var deptA = depts[0];
        var deptB = depts[1];

        var now = DateTime.UtcNow;
        var eligibleVerified = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            Title = "Dept A Verified Normal",
            CategoryName = "Water",
            ApproximateArea = "Area 1",
            Status = ComplaintStatus.VerifiedAssigned,
            OfficialPriority = PriorityLevel.Normal,
            AssignedDepartmentId = deptA.Id,
            AssignedDepartmentName = deptA.Name,
            AckDeadlineUtc = now.AddHours(8),
            CreatedAtUtc = now.AddMinutes(-10)
        };
        var eligibleTransferredHigh = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            Title = "Dept A Transferred High",
            CategoryName = "Water",
            ApproximateArea = "Area 2",
            Status = ComplaintStatus.Transferred,
            OfficialPriority = PriorityLevel.High,
            AssignedDepartmentId = deptA.Id,
            AssignedDepartmentName = deptA.Name,
            AckDeadlineUtc = now.AddHours(4),
            CreatedAtUtc = now.AddMinutes(-5)
        };
        var ineligibleOtherDept = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            Title = "Dept B Critical Should Be Excluded",
            CategoryName = "Roads",
            ApproximateArea = "Area 3",
            Status = ComplaintStatus.InProgress,
            OfficialPriority = PriorityLevel.Critical,
            AssignedDepartmentId = deptB.Id,
            AssignedDepartmentName = deptB.Name,
            CreatedAtUtc = now.AddMinutes(-20)
        };
        var ineligibleClosed = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            Title = "Dept A Resolved Should Be Excluded",
            CategoryName = "Water",
            ApproximateArea = "Area 4",
            Status = ComplaintStatus.ResolvedCitizenConfirmed,
            OfficialPriority = PriorityLevel.Critical,
            AssignedDepartmentId = deptA.Id,
            AssignedDepartmentName = deptA.Name,
            CreatedAtUtc = now.AddMinutes(-30)
        };
        var ineligibleAwaitingReview = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            Title = "Dept A Awaiting Review Should Be Excluded",
            CategoryName = "Water",
            ApproximateArea = "Area 5",
            Status = ComplaintStatus.AwaitingCitizenReview,
            OfficialPriority = PriorityLevel.Critical,
            AssignedDepartmentId = deptA.Id,
            AssignedDepartmentName = deptA.Name,
            CreatedAtUtc = now.AddMinutes(-25)
        };

        var inserted = new[] { eligibleVerified, eligibleTransferredHigh, ineligibleOtherDept, ineligibleClosed, ineligibleAwaitingReview };
        await context.Complaints.InsertManyAsync(inserted);

        try
        {
            var deptALogger = LoggerFactory.Create(b => { }).CreateLogger<DepartmentController>();
            var controller = new DepartmentController(context, workflowService, deptALogger);
            var officerA = CreatePrincipal("off_a", "Officer A", UserRole.DepartmentOfficer, deptA.Id, deptA.Name);
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = officerA }
            };

            var actionResult = await controller.Queue(null, null, null);
            var viewResult = Assert.IsType<ViewResult>(actionResult);
            var vm = Assert.IsType<DepartmentQueueViewModel>(viewResult.Model);

            var returnedIds = vm.Complaints.Select(c => c.PublicComplaintId).ToHashSet();
            Assert.Contains(eligibleVerified.PublicComplaintId, returnedIds);
            Assert.Contains(eligibleTransferredHigh.PublicComplaintId, returnedIds);
            Assert.DoesNotContain(ineligibleOtherDept.PublicComplaintId, returnedIds);
            Assert.DoesNotContain(ineligibleClosed.PublicComplaintId, returnedIds);
            Assert.DoesNotContain(ineligibleAwaitingReview.PublicComplaintId, returnedIds);

            Assert.NotNull(vm.NextRecommendedTask);
            Assert.All(vm.Complaints, c => Assert.Equal(deptA.Id, c.AssignedDepartmentId));
        }
        finally
        {
            var ids = inserted.Select(c => c.Id).ToList();
            await context.Complaints.DeleteManyAsync(c => ids.Contains(c.Id));
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    // =========================================================================
    // 2. DICTIONARY PUBLIC LOOKUP CACHE TESTS
    // =========================================================================

    [Fact]
    [Trait("Category", "Unit")]
    public void PublicComplaintDictionaryCache_HitMissAndInvalidation_ShouldBeThreadSafe()
    {
        var cache = new PublicComplaintDictionaryCache();
        var dto = new PublicComplaintLookupDto(
            PublicComplaintId: "GD-20261206-7K9A",
            Title: "Cached Water Leak",
            CategoryName: "Water Pipe Leak",
            ApproximateArea: "Sector F-8",
            Status: ComplaintStatus.InProgress,
            OfficialPriority: PriorityLevel.High,
            AssignedDepartmentName: "Water and Sanitation",
            CreatedAtUtc: DateTime.UtcNow,
            UpdatedAtUtc: DateTime.UtcNow,
            Timeline: new List<PublicTimelineEntryDto>());

        Assert.False(cache.TryGet("GD-20261206-7K9A", out _));

        cache.Set(dto);
        Assert.True(cache.TryGet("GD-20261206-7K9A", out var fetched));
        Assert.NotNull(fetched);
        Assert.Equal("Cached Water Leak", fetched!.Title);
        Assert.Equal(1, cache.Count);

        cache.Invalidate("GD-20261206-7K9A");
        Assert.False(cache.TryGet("GD-20261206-7K9A", out _));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PublicComplaintDictionaryCache_10MinuteTtlExpiration_ShouldEvictExpiredEntriesDeterministically()
    {
        var startUtc = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(startUtc);
        var cache = new PublicComplaintDictionaryCache(clock);

        var dto = new PublicComplaintLookupDto(
            PublicComplaintId: "GD-20261206-TTL1",
            Title: "TTL Test Complaint",
            CategoryName: "Water",
            ApproximateArea: "Sector G-9",
            Status: ComplaintStatus.Submitted,
            OfficialPriority: null,
            AssignedDepartmentName: null,
            CreatedAtUtc: startUtc.UtcDateTime,
            UpdatedAtUtc: null,
            Timeline: new List<PublicTimelineEntryDto>());

        cache.Set(dto);
        Assert.True(cache.TryGet("GD-20261206-TTL1", out _));

        clock.Advance(TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(59));
        Assert.True(cache.TryGet("GD-20261206-TTL1", out var beforeExpiry));
        Assert.NotNull(beforeExpiry);

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.False(cache.TryGet("GD-20261206-TTL1", out var afterExpiry));
        Assert.Null(afterExpiry);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task PublicComplaintDictionaryCache_ConcurrentReadsWritesAndInvalidations_ShouldCompleteWithoutExceptions()
    {
        var cache = new PublicComplaintDictionaryCache();
        var tasks = new List<Task>();

        for (int worker = 0; worker < 60; worker++)
        {
            int workerIndex = worker;
            tasks.Add(Task.Run(() =>
            {
                var publicId = $"GD-20261206-C{(workerIndex % 5):D3}";
                var dto = new PublicComplaintLookupDto(
                    PublicComplaintId: publicId,
                    Title: $"Concurrent Title {workerIndex}",
                    CategoryName: "Water",
                    ApproximateArea: "Sector F-6",
                    Status: ComplaintStatus.InProgress,
                    OfficialPriority: PriorityLevel.Normal,
                    AssignedDepartmentName: "Water and Sanitation",
                    CreatedAtUtc: DateTime.UtcNow,
                    UpdatedAtUtc: DateTime.UtcNow,
                    Timeline: new List<PublicTimelineEntryDto>());

                if (workerIndex % 3 == 0)
                {
                    cache.Set(dto);
                }
                else if (workerIndex % 3 == 1)
                {
                    if (cache.TryGet(publicId, out var readDto) && readDto != null)
                    {
                        Assert.Equal(publicId, readDto.PublicComplaintId);
                    }
                }
                else
                {
                    cache.Invalidate(publicId);
                }
            }));
        }

        await Task.WhenAll(tasks);

        var finalDto = new PublicComplaintLookupDto(
            "GD-20261206-FINL", "Final Check", "Water", "Area", ComplaintStatus.Submitted,
            null, null, DateTime.UtcNow, null, new List<PublicTimelineEntryDto>());
        cache.Set(finalDto);
        Assert.True(cache.TryGet("GD-20261206-FINL", out var verified));
        Assert.Equal("Final Check", verified!.Title);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task PublicLookupCache_InternalOnlyChangesDoNotInvalidate_WhilePublicVisibleChangesInvalidate()
    {
        var (cache, lookupService, workflowService, evidenceService, _, _, context, _, tempRoot) = CreateFullDsaStack();
        var depts = await context.Departments.Find(d => d.IsActive).Limit(2).ToListAsync();
        Assert.True(depts.Count >= 2);
        var deptA = depts[0];
        var deptB = depts[1];

        var publicId = PublicIdGenerator.Generate();
        var complaint = new Complaint
        {
            PublicComplaintId = publicId,
            CitizenId = "cit_cache_inv",
            Title = "Cache Invalidation Behavior Test",
            Description = "Testing internal-only vs public-visible cache invalidation.",
            ApproximateArea = "Sector G-10",
            Status = ComplaintStatus.InProgress,
            OfficialPriority = PriorityLevel.High,
            AssignedDepartmentId = deptA.Id,
            AssignedDepartmentName = deptA.Name,
            CreatedAtUtc = DateTime.UtcNow.AddHours(-2),
            AcknowledgedAtUtc = DateTime.UtcNow.AddHours(-1)
        };
        await context.Complaints.InsertOneAsync(complaint);

        try
        {
            var initialLookup = await lookupService.LookupByPublicIdAsync(publicId);
            Assert.True(initialLookup.Success);
            Assert.True(cache.TryGet(publicId, out _));

            var officerA = CreatePrincipal("off_a", "Officer A", UserRole.DepartmentOfficer, deptA.Id, deptA.Name);
            var internalUpload = await evidenceService.UploadEvidenceAsync(
                new UploadEvidenceInput(
                    complaint.Id,
                    EvidenceType.DepartmentOperational,
                    IsInternal: true,
                    Caption: "CONFIDENTIAL_INTERNAL_DOC",
                    Files: new[] { CreateJpegFormFile("secret_internal_memo.jpg") }),
                officerA);
            Assert.True(internalUpload.Success);

            Assert.True(cache.TryGet(publicId, out var stillCached));
            Assert.Equal(ComplaintStatus.InProgress, stillCached!.Status);

            var transferResult = await workflowService.TransferComplaintAsync(
                new TransferComplaintInput(complaint.Id, deptB.Id, "Routing to destination department."),
                officerA);
            Assert.True(transferResult.Success);

            Assert.False(cache.TryGet(publicId, out _));

            var refreshedLookup = await lookupService.LookupByPublicIdAsync(publicId);
            Assert.True(refreshedLookup.Success);
            Assert.Equal(ComplaintStatus.Transferred, refreshedLookup.Value!.Status);
            Assert.Equal(deptB.Name, refreshedLookup.Value.AssignedDepartmentName);
            Assert.All(refreshedLookup.Value.Timeline, t => Assert.DoesNotContain("secret_internal_memo", t.PublicSummary));
        }
        finally
        {
            await context.Complaints.DeleteOneAsync(c => c.Id == complaint.Id);
            await context.ComplaintActions.DeleteManyAsync(a => a.ComplaintId == complaint.Id);
            await context.EvidenceAttachments.DeleteManyAsync(e => e.ComplaintId == complaint.Id);
            await context.Notifications.DeleteManyAsync(n => n.ComplaintId == complaint.Id);
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    // =========================================================================
    // 3. SEARCH & SORTING ALGORITHMS TESTS
    // =========================================================================

    [Fact]
    [Trait("Category", "Unit")]
    public void CustomMergeSort_And_BinarySearch_ShouldSortStableAndSearchEfficiently()
    {
        var items = new[] { 5, 2, 9, 1, 5, 6 };
        var sorted = CustomMergeSort.Sort(items, (a, b) => a.CompareTo(b));

        Assert.Equal(new[] { 1, 2, 5, 5, 6, 9 }, sorted);

        var idx = CustomBinarySearch.FindIndex(sorted, 5, x => x);
        Assert.True(idx >= 0);
        Assert.Equal(5, sorted[idx]);

        Assert.Equal(-1, CustomBinarySearch.FindIndex(sorted, 99, x => x));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void CustomMergeSort_StabilityTest_ShouldPreserveOriginalOrderForEqualSortKeys()
    {
        var items = new List<(PriorityLevel Priority, string OriginalTag)>
        {
            (PriorityLevel.Normal, "Tag-1"),
            (PriorityLevel.High, "Tag-High"),
            (PriorityLevel.Normal, "Tag-2"),
            (PriorityLevel.Low, "Tag-Low"),
            (PriorityLevel.Normal, "Tag-3"),
            (PriorityLevel.Normal, "Tag-4")
        };

        var sorted = CustomMergeSort.Sort(items, (a, b) => ((int)b.Priority).CompareTo((int)a.Priority));

        Assert.Equal("Tag-High", sorted[0].OriginalTag);
        Assert.Equal("Tag-1", sorted[1].OriginalTag);
        Assert.Equal("Tag-2", sorted[2].OriginalTag);
        Assert.Equal("Tag-3", sorted[3].OriginalTag);
        Assert.Equal("Tag-4", sorted[4].OriginalTag);
        Assert.Equal("Tag-Low", sorted[5].OriginalTag);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ComplaintSearchEngine_ExactPublicIdAndAliases_ShouldUseBinarySearchAndMatchProgress()
    {
        var list = new List<Complaint>
        {
            new() { PublicComplaintId = "GD-20261201-ZZZZ", Title = "Road Pothole", Status = ComplaintStatus.InProgress, OfficialPriority = PriorityLevel.High },
            new() { PublicComplaintId = "GD-20261201-AAAA", Title = "Broken Pipe", Status = ComplaintStatus.VerifiedAssigned, OfficialPriority = PriorityLevel.Normal },
            new() { PublicComplaintId = "GD-20261201-MMMM", Title = "Streetlight", Status = ComplaintStatus.InProgress, OfficialPriority = PriorityLevel.Low }
        };

        // Exact Public ID lookup triggers CustomMergeSort + CustomBinarySearch
        var exact = ComplaintSearchEngine.SearchComplaints(list, "gd-20261201-mmmm", null, null);
        Assert.Single(exact);
        Assert.Equal("GD-20261201-MMMM", exact[0].PublicComplaintId);

        // Non-existent exact Public ID returns empty
        var missing = ComplaintSearchEngine.SearchComplaints(list, "GD-20261201-9999", null, null);
        Assert.Empty(missing);

        // Shorthand UI filter aliases ("progress", "verified") match accurately
        var inProgress = ComplaintSearchEngine.SearchComplaints(list, null, "progress", null);
        Assert.Equal(2, inProgress.Count);
        var verified = ComplaintSearchEngine.SearchComplaints(list, null, "verified", null);
        Assert.Single(verified);
    }

    // =========================================================================
    // 4. DUPLICATE & RECURRING COMPLAINT SUGGESTIONS TESTS
    // =========================================================================

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ComplaintSimilarityEngine_ShouldIdentifyCandidatesAboveThreshold_WithoutAutoModifying()
    {
        var (_, _, _, _, _, similarityEngine, context, _, tempRoot) = CreateFullDsaStack();
        var dept = await context.Departments.Find(d => d.IsActive).FirstOrDefaultAsync();
        Assert.NotNull(dept);

        var baseTime = DateTime.UtcNow.AddHours(-2);
        var targetId = PublicIdGenerator.Generate();
        var existingId = PublicIdGenerator.Generate();

        var target = new Complaint
        {
            PublicComplaintId = targetId,
            CitizenId = "cit_sim_1",
            Title = "Major Water Pipe Leak on Main Boulevard",
            CategoryId = "cat_water",
            CategoryName = "Broken Water Pipe / Leak",
            ApproximateArea = "Sector G-10/4 Main Boulevard",
            Status = ComplaintStatus.Submitted,
            CreatedAtUtc = baseTime
        };

        var similarExisting = new Complaint
        {
            PublicComplaintId = existingId,
            CitizenId = "cit_sim_2",
            Title = "Water Pipe Burst on Main Boulevard",
            CategoryId = "cat_water",
            CategoryName = "Broken Water Pipe / Leak",
            ApproximateArea = "Sector G-10 Main Boulevard",
            Status = ComplaintStatus.VerifiedAssigned,
            AssignedDepartmentId = dept.Id,
            CreatedAtUtc = baseTime.AddHours(-1)
        };

        await context.Complaints.InsertManyAsync(new[] { target, similarExisting });

        try
        {
            var suggestions = await similarityEngine.FindSimilarComplaintsAsync(target);
            Assert.NotEmpty(suggestions);
            var topMatch = suggestions[0];

            Assert.Equal(existingId, topMatch.CandidatePublicComplaintId);
            Assert.True(topMatch.SimilarityPercentage >= 70, $"Expected >= 70% similarity, got {topMatch.SimilarityPercentage}%");
            Assert.Contains("High Similarity", topMatch.SimilarityLevel);

            var reloadedTarget = await context.Complaints.Find(c => c.Id == target.Id).FirstOrDefaultAsync();
            Assert.Equal(ComplaintStatus.Submitted, reloadedTarget!.Status);
        }
        finally
        {
            await context.Complaints.DeleteManyAsync(c => c.PublicComplaintId == targetId || c.PublicComplaintId == existingId);
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ComplaintSimilarityEngine_ZeroPiiVerification_ShouldNeverMatchOrExposePrivateFields()
    {
        var (_, _, _, _, _, similarityEngine, context, _, tempRoot) = CreateFullDsaStack();
        var baseTime = DateTime.UtcNow.AddHours(-1);

        const string sharedName = "Tariq Mahmood Private";
        const string sharedEmail = "tariq.mahmood.private@example.com";
        const string sharedPrivateDetails = "Phone 0300-1234567 House 14 Street 9 F-6/2 Islamabad";

        var target = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            CitizenId = "cit_pii_1",
            CitizenFullName = sharedName,
            CitizenEmail = sharedEmail,
            Title = "Streetlight Outage",
            Description = sharedPrivateDetails,
            CategoryId = "cat_pii_a",
            CategoryName = "Traffic Signal Malfunction",
            ApproximateArea = "Sector F-6",
            Status = ComplaintStatus.Submitted,
            CreatedAtUtc = baseTime
        };

        var unrelatedWithIdenticalPii = new Complaint
        {
            PublicComplaintId = PublicIdGenerator.Generate(),
            CitizenId = "cit_pii_2",
            CitizenFullName = sharedName,
            CitizenEmail = sharedEmail,
            Title = "School Roof Damage",
            Description = sharedPrivateDetails,
            CategoryId = "cat_pii_b",
            CategoryName = "School Facility Damage",
            ApproximateArea = "Sector I-10",
            Status = ComplaintStatus.Submitted,
            CreatedAtUtc = baseTime.AddMinutes(-5)
        };

        await context.Complaints.InsertManyAsync(new[] { target, unrelatedWithIdenticalPii });

        try
        {
            var suggestions = await similarityEngine.FindSimilarComplaintsAsync(target);
            Assert.DoesNotContain(suggestions, s => s.CandidatePublicComplaintId == unrelatedWithIdenticalPii.PublicComplaintId);

            var vmType = typeof(DuplicateSuggestionViewModel);
            Assert.Null(vmType.GetProperty("CitizenFullName"));
            Assert.Null(vmType.GetProperty("CitizenEmail"));
            Assert.Null(vmType.GetProperty("CitizenId"));
            Assert.Null(vmType.GetProperty("Description"));
            Assert.Null(vmType.GetProperty("InternalNotes"));
        }
        finally
        {
            await context.Complaints.DeleteManyAsync(c => c.Id == target.Id || c.Id == unrelatedWithIdenticalPii.Id);
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    // =========================================================================
    // 5. DIRECTED TRANSFER GRAPH: DFS CYCLE DETECTION & BFS REACHABILITY TESTS
    // =========================================================================

    [Fact]
    [Trait("Category", "Unit")]
    public void DepartmentTransferGraph_DfsCycleDetection_ShouldDetectPingPongAndReportCleanDag()
    {
        var depts = new List<Department>
        {
            new() { Id = "d_ms", Name = "Municipal Services", Code = "MS" },
            new() { Id = "d_ws", Name = "Water and Sanitation", Code = "WS" },
            new() { Id = "d_pe", Name = "Public Education", Code = "PE" }
        };

        // 1. Acyclic DAG: MS -> WS -> PE (0 cycles)
        var dagActions = new List<ComplaintAction>
        {
            new() { PublicComplaintId = "GD-DAG-1", FromDepartmentId = "d_ms", FromDepartmentName = "Municipal Services", ToDepartmentId = "d_ws", ToDepartmentName = "Water and Sanitation", TimestampUtc = DateTime.UtcNow.AddMinutes(-10) },
            new() { PublicComplaintId = "GD-DAG-1", FromDepartmentId = "d_ws", FromDepartmentName = "Water and Sanitation", ToDepartmentId = "d_pe", ToDepartmentName = "Public Education", TimestampUtc = DateTime.UtcNow.AddMinutes(-5) }
        };

        var dagGraph = DepartmentTransferGraph.BuildFromActions(depts, dagActions);
        Assert.Equal(3, dagGraph.VertexCount);
        Assert.Equal(2, dagGraph.EdgeCount);
        Assert.Empty(dagGraph.DetectRoutingCycles());
        Assert.Empty(dagGraph.GetPingPongComplaints());

        // 2. Cyclic Ping-Pong: MS -> PE -> MS
        var cyclicActions = new List<ComplaintAction>
        {
            new() { PublicComplaintId = "GD-LOOP-1", FromDepartmentId = "d_ms", FromDepartmentName = "Municipal Services", ToDepartmentId = "d_pe", ToDepartmentName = "Public Education", TimestampUtc = DateTime.UtcNow.AddMinutes(-10) },
            new() { PublicComplaintId = "GD-LOOP-1", FromDepartmentId = "d_pe", FromDepartmentName = "Public Education", ToDepartmentId = "d_ms", ToDepartmentName = "Municipal Services", TimestampUtc = DateTime.UtcNow.AddMinutes(-5) }
        };

        var cyclicGraph = DepartmentTransferGraph.BuildFromActions(depts, cyclicActions);
        var cycles = cyclicGraph.DetectRoutingCycles();
        Assert.Single(cycles);
        Assert.Equal(3, cycles[0].DepartmentPathNames.Count);
        Assert.Single(cyclicGraph.GetPingPongComplaints());
        Assert.Equal("GD-LOOP-1", cyclicGraph.GetPingPongComplaints()[0].PublicComplaintId);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void DepartmentTransferGraph_BfsReachability_ShouldComputeShortestHopDistances()
    {
        var depts = new List<Department>
        {
            new() { Id = "d_ms", Name = "Municipal Services", Code = "MS" },
            new() { Id = "d_ws", Name = "Water and Sanitation", Code = "WS" },
            new() { Id = "d_tr", Name = "Transport and Roads", Code = "TR" },
            new() { Id = "d_ph", Name = "Public Health", Code = "PH" }
        };

        var actions = new List<ComplaintAction>
        {
            new() { PublicComplaintId = "GD-BFS-1", FromDepartmentId = "d_ms", FromDepartmentName = "Municipal Services", ToDepartmentId = "d_ws", ToDepartmentName = "Water and Sanitation", TimestampUtc = DateTime.UtcNow.AddMinutes(-10) },
            new() { PublicComplaintId = "GD-BFS-2", FromDepartmentId = "d_ws", FromDepartmentName = "Water and Sanitation", ToDepartmentId = "d_tr", ToDepartmentName = "Transport and Roads", TimestampUtc = DateTime.UtcNow.AddMinutes(-5) }
        };

        var graph = DepartmentTransferGraph.BuildFromActions(depts, actions);
        var reachable = graph.FindReachableDepartmentsBfs("d_ms");

        Assert.Equal(2, reachable.Count);
        Assert.Contains(reachable, r => r.DepartmentCode == "WS" && r.Hops == 1);
        Assert.Contains(reachable, r => r.DepartmentCode == "TR" && r.Hops == 2);
        Assert.DoesNotContain(reachable, r => r.DepartmentCode == "PH"); // Unreachable
    }
}
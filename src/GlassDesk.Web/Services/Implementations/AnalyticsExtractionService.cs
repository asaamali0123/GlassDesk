using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Models.Dtos;
using GlassDesk.Web.Services.Interfaces;
using MongoDB.Driver;

namespace GlassDesk.Web.Services.Implementations;

public class AnalyticsExtractionService : IAnalyticsExtractionService
{
    private readonly GlassDeskDbContext _context;
    private readonly ISlaService _slaService;
    private readonly TimeProvider _timeProvider;

    private const string CurrentSchemaVersion = "1.0.0";
    public const int DefaultPageSize = 100;
    public const int MaxPageSize = 500;

    public AnalyticsExtractionService(
        GlassDeskDbContext context,
        ISlaService slaService,
        TimeProvider? timeProvider = null)
    {
        _context = context;
        _slaService = slaService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<WorkflowResult<AnalyticsExtractResponseDto>> ExtractAnonymizedBatchAsync(
        AnalyticsExtractRequest request,
        CancellationToken cancellationToken = default)
    {
        // 1. Validate pagination boundaries
        if (request.Page < 1)
        {
            return WorkflowResult<AnalyticsExtractResponseDto>.Fail("Validation error: Page must be greater than or equal to 1.");
        }

        if (request.PageSize < 1 || request.PageSize > MaxPageSize)
        {
            return WorkflowResult<AnalyticsExtractResponseDto>.Fail($"Validation error: PageSize must be between 1 and {MaxPageSize}.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var updatedSinceUtc = NormalizeToUtc(request.UpdatedSinceUtc);
        var snapshotUpperBound = NormalizeToUtc(request.SnapshotUpperBoundUtc) ?? now;
        var afterUpdatedAtUtc = NormalizeToUtc(request.AfterUpdatedAtUtc);
        var afterCreatedAtUtc = NormalizeToUtc(request.AfterCreatedAtUtc);
        var afterPublicId = string.IsNullOrWhiteSpace(request.AfterPublicComplaintId)
            ? null
            : request.AfterPublicComplaintId.Trim();

        var isIncremental = updatedSinceUtc.HasValue;

        if (isIncremental && updatedSinceUtc!.Value > snapshotUpperBound)
        {
            return WorkflowResult<AnalyticsExtractResponseDto>.Fail(
                "Validation error: updatedSinceUtc cannot be greater than snapshotUpperBoundUtc.");
        }

        if (afterUpdatedAtUtc.HasValue && afterPublicId == null)
        {
            return WorkflowResult<AnalyticsExtractResponseDto>.Fail(
                "Validation error: afterPublicComplaintId is required when afterUpdatedAtUtc is specified.");
        }

        if (afterCreatedAtUtc.HasValue && afterPublicId == null)
        {
            return WorkflowResult<AnalyticsExtractResponseDto>.Fail(
                "Validation error: afterPublicComplaintId is required when afterCreatedAtUtc is specified.");
        }

        if (isIncremental && afterCreatedAtUtc.HasValue)
        {
            return WorkflowResult<AnalyticsExtractResponseDto>.Fail(
                "Validation error: afterCreatedAtUtc is only valid for full extraction; use afterUpdatedAtUtc for incremental extraction.");
        }

        if (!isIncremental && afterUpdatedAtUtc.HasValue)
        {
            return WorkflowResult<AnalyticsExtractResponseDto>.Fail(
                "Validation error: afterUpdatedAtUtc requires updatedSinceUtc (incremental extraction mode).");
        }

        if (!isIncremental && afterPublicId != null && !afterCreatedAtUtc.HasValue)
        {
            return WorkflowResult<AnalyticsExtractResponseDto>.Fail(
                "Validation error: afterCreatedAtUtc is required when afterPublicComplaintId is specified in full extraction mode.");
        }

        if (isIncremental && request.Page > 1 && afterPublicId == null)
        {
            return WorkflowResult<AnalyticsExtractResponseDto>.Fail(
                "Validation error: Incremental extraction does not support offset pagination (page > 1 without keyset cursor). Supply afterPublicComplaintId from the previous page.");
        }

        var effectivePageSize = request.PageSize;

        // 2. Build fixed snapshot window filter and keyset cursor filter
        FilterDefinition<Complaint> windowFilter;
        FilterDefinition<Complaint>? cursorFilter = null;

        if (isIncremental)
        {
            var since = updatedSinceUtc!.Value;
            windowFilter = Builders<Complaint>.Filter.Or(
                Builders<Complaint>.Filter.And(
                    Builders<Complaint>.Filter.Ne(c => c.UpdatedAtUtc, null),
                    Builders<Complaint>.Filter.Gte(c => c.UpdatedAtUtc, since),
                    Builders<Complaint>.Filter.Lte(c => c.UpdatedAtUtc, snapshotUpperBound)
                ),
                Builders<Complaint>.Filter.And(
                    Builders<Complaint>.Filter.Eq(c => c.UpdatedAtUtc, null),
                    Builders<Complaint>.Filter.Gte(c => c.CreatedAtUtc, since),
                    Builders<Complaint>.Filter.Lte(c => c.CreatedAtUtc, snapshotUpperBound)
                )
            );

            if (afterPublicId != null)
            {
                if (afterUpdatedAtUtc.HasValue)
                {
                    var afterUpd = afterUpdatedAtUtc.Value;
                    cursorFilter = Builders<Complaint>.Filter.Or(
                        Builders<Complaint>.Filter.Gt(c => c.UpdatedAtUtc, afterUpd),
                        Builders<Complaint>.Filter.And(
                            Builders<Complaint>.Filter.Eq(c => c.UpdatedAtUtc, afterUpd),
                            Builders<Complaint>.Filter.Gt(c => c.PublicComplaintId, afterPublicId)
                        )
                    );
                }
                else
                {
                    // Cursor resides inside the UpdatedAtUtc == null section (nulls sort before DateTimes)
                    cursorFilter = Builders<Complaint>.Filter.Or(
                        Builders<Complaint>.Filter.And(
                            Builders<Complaint>.Filter.Eq(c => c.UpdatedAtUtc, null),
                            Builders<Complaint>.Filter.Gt(c => c.PublicComplaintId, afterPublicId)
                        ),
                        Builders<Complaint>.Filter.Ne(c => c.UpdatedAtUtc, null)
                    );
                }
            }
        }
        else
        {
            windowFilter = Builders<Complaint>.Filter.Lte(c => c.CreatedAtUtc, snapshotUpperBound);

            if (afterPublicId != null && afterCreatedAtUtc.HasValue)
            {
                var afterCreated = afterCreatedAtUtc.Value;
                cursorFilter = Builders<Complaint>.Filter.Or(
                    Builders<Complaint>.Filter.Gt(c => c.CreatedAtUtc, afterCreated),
                    Builders<Complaint>.Filter.And(
                        Builders<Complaint>.Filter.Eq(c => c.CreatedAtUtc, afterCreated),
                        Builders<Complaint>.Filter.Gt(c => c.PublicComplaintId, afterPublicId)
                    )
                );
            }
        }

        var queryFilter = cursorFilter != null
            ? Builders<Complaint>.Filter.And(windowFilter, cursorFilter)
            : windowFilter;

        // 3. Count total complaints inside the fixed snapshot window
        var totalComplaints = (int)await _context.Complaints.CountDocumentsAsync(windowFilter, cancellationToken: cancellationToken);
        var totalPages = totalComplaints == 0 ? 0 : (int)Math.Ceiling((double)totalComplaints / effectivePageSize);

        // 4. Fetch effectivePageSize + 1 rows deterministically to detect HasMore without drift
        IFindFluent<Complaint, Complaint> findQuery;
        if (isIncremental)
        {
            findQuery = _context.Complaints
                .Find(queryFilter)
                .SortBy(c => c.UpdatedAtUtc)
                .ThenBy(c => c.PublicComplaintId)
                .Limit(effectivePageSize + 1);
        }
        else if (afterPublicId != null)
        {
            findQuery = _context.Complaints
                .Find(queryFilter)
                .SortBy(c => c.CreatedAtUtc)
                .ThenBy(c => c.PublicComplaintId)
                .Limit(effectivePageSize + 1);
        }
        else
        {
            var skipCount = (request.Page - 1) * effectivePageSize;
            findQuery = _context.Complaints
                .Find(queryFilter)
                .SortBy(c => c.CreatedAtUtc)
                .ThenBy(c => c.PublicComplaintId)
                .Skip(skipCount)
                .Limit(effectivePageSize + 1);
        }

        var rawBatch = await findQuery.ToListAsync(cancellationToken);
        var hasMore = rawBatch.Count > effectivePageSize;
        var complaints = hasMore ? rawBatch.Take(effectivePageSize).ToList() : rawBatch;

        DateTime? nextCursorUpdatedAtUtc = null;
        DateTime? nextCursorCreatedAtUtc = null;
        string? nextCursorPublicComplaintId = null;

        if (hasMore && complaints.Count > 0)
        {
            var lastComplaint = complaints[^1];
            nextCursorPublicComplaintId = lastComplaint.PublicComplaintId;
            if (isIncremental)
            {
                nextCursorUpdatedAtUtc = lastComplaint.UpdatedAtUtc;
            }
            else
            {
                nextCursorCreatedAtUtc = lastComplaint.CreatedAtUtc;
            }
        }

        var extractionMode = isIncremental ? "Incremental" : "Full";

        // 5. Reference Catalogs & Active SLA Policy
        var departments = await _context.Departments.Find(_ => true).SortBy(d => d.Name).ToListAsync(cancellationToken);
        var categories = await _context.Categories.Find(_ => true).SortBy(c => c.Name).ToListAsync(cancellationToken);
        var activeSla = await _slaService.GetActivePolicyAsync();

        var deptDtos = departments.Select(d => new DepartmentExtractDto(d.Id, d.Name, d.Code)).ToList();
        var catDtos = categories.Select(c => new CategoryExtractDto(c.Id, c.Name, c.DefaultDepartmentId)).ToList();
        var slaDto = new ActiveSlaPolicyExtractDto(
            activeSla.Version,
            activeSla.CriticalAckHours,
            activeSla.CriticalResolutionHours,
            activeSla.HighAckHours,
            activeSla.HighResolutionHours,
            activeSla.NormalAckHours,
            activeSla.NormalResolutionHours,
            activeSla.LowAckHours,
            activeSla.LowResolutionHours);

        if (complaints.Count == 0)
        {
            return WorkflowResult<AnalyticsExtractResponseDto>.Ok(new AnalyticsExtractResponseDto(
                SchemaVersion: CurrentSchemaVersion,
                ExtractedAtUtc: now,
                Page: request.Page,
                PageSize: effectivePageSize,
                TotalPages: totalPages,
                TotalComplaints: totalComplaints,
                ActiveSlaPolicy: slaDto,
                Departments: deptDtos,
                Categories: catDtos,
                Complaints: new List<AnonymizedComplaintExtractDto>(),
                SnapshotUpperBoundUtc: snapshotUpperBound,
                HasMore: false,
                NextCursorUpdatedAtUtc: null,
                NextCursorCreatedAtUtc: null,
                NextCursorPublicComplaintId: null,
                ExtractionMode: extractionMode));
        }

        // 6. Batched auxiliary loads (zero N+1 queries)
        var complaintInternalIds = complaints.Select(c => c.Id).ToList();

        // 6a. ComplaintActions: strictly non-PII lifecycle metadata projected
        var actionFilter = Builders<ComplaintAction>.Filter.In(a => a.ComplaintId, complaintInternalIds);
        var rawActions = await _context.ComplaintActions
            .Find(actionFilter)
            .SortBy(a => a.TimestampUtc)
            .ToListAsync(cancellationToken);

        var actionsByComplaintId = rawActions
            .GroupBy(a => a.ComplaintId)
            .ToDictionary(g => g.Key, g => g.Select(a => new AnonymizedLifecycleEventDto(
                a.ActionType,
                (int)a.ActorRole,
                a.FromStatus.HasValue ? (int)a.FromStatus.Value : null,
                (int)a.ToStatus,
                a.FromDepartmentId,
                a.FromDepartmentName,
                a.ToDepartmentId,
                a.ToDepartmentName,
                a.PreviousAcknowledgedAtUtc,
                a.TimestampUtc
            )).ToList());

        // 6b. EvidenceAttachment counts by type (excluding all filenames, paths, captions, and bytes)
        var evidenceFilter = Builders<EvidenceAttachment>.Filter.And(
            Builders<EvidenceAttachment>.Filter.In(e => e.ComplaintId, complaintInternalIds),
            Builders<EvidenceAttachment>.Filter.Eq(e => e.IsDeleted, false)
        );
        var activeEvidence = await _context.EvidenceAttachments
            .Find(evidenceFilter)
            .Project(e => new { e.ComplaintId, e.EvidenceType })
            .ToListAsync(cancellationToken);

        var evidenceCountsByComplaintId = activeEvidence
            .GroupBy(e => e.ComplaintId)
            .ToDictionary(g => g.Key, g => new
            {
                Citizen = g.Count(x => x.EvidenceType == EvidenceType.CitizenInitial || x.EvidenceType == EvidenceType.CitizenFollowUp),
                Operational = g.Count(x => x.EvidenceType == EvidenceType.DepartmentOperational),
                Resolution = g.Count(x => x.EvidenceType == EvidenceType.ResolutionEvidence)
            });

        // 6c. ComplaintFeedback rating only (excluding private Comment text)
        var feedbackFilter = Builders<ComplaintFeedback>.Filter.In(f => f.ComplaintId, complaintInternalIds);
        var feedbackRatings = await _context.ComplaintFeedbacks
            .Find(feedbackFilter)
            .Project(f => new { f.ComplaintId, f.Rating })
            .ToListAsync(cancellationToken);

        var ratingsByComplaintId = feedbackRatings
            .GroupBy(f => f.ComplaintId)
            .ToDictionary(g => g.Key, g => g.First().Rating);

        // 7. Assemble anonymized extraction DTOs
        var complaintDtos = complaints.Select(c =>
        {
            actionsByComplaintId.TryGetValue(c.Id, out var complaintEvents);
            evidenceCountsByComplaintId.TryGetValue(c.Id, out var evCounts);

            int? resolvedCitizenRating = null;
            if (c.HasCitizenFeedback &&
                ratingsByComplaintId.TryGetValue(c.Id, out var rawRating) &&
                rawRating is >= 1 and <= 5)
            {
                resolvedCitizenRating = rawRating;
            }

            var slaPeriodDtos = (c.SlaPeriods ?? new List<SlaPeriodRecord>()).Select(p => new AnonymizedSlaPeriodDto(
                p.PeriodId,
                p.CycleNumber,
                p.PeriodType,
                p.TriggerAction,
                p.DepartmentId,
                p.DepartmentName,
                (int)p.Priority,
                p.TargetHours,
                p.PolicyVersion,
                p.StartedAtUtc,
                p.DeadlineUtc,
                p.CompletedAtUtc,
                p.Outcome,
                p.MetSla,
                p.OverdueFlaggedAtUtc
            )).ToList();

            return new AnonymizedComplaintExtractDto(
                PublicComplaintId: c.PublicComplaintId,
                CategoryId: c.CategoryId,
                CategoryName: c.CategoryName,
                AssignedDepartmentId: c.AssignedDepartmentId,
                AssignedDepartmentName: c.AssignedDepartmentName,
                ApproximateArea: c.ApproximateArea,
                CitizenUrgency: (int)c.CitizenUrgency,
                OfficialPriority: c.OfficialPriority.HasValue ? (int)c.OfficialPriority.Value : null,
                Status: (int)c.Status,
                TransferCount: c.TransferCount,
                ReopenCount: c.ReopenCount,
                HasCitizenFeedback: c.HasCitizenFeedback,
                CitizenRating: resolvedCitizenRating,
                CitizenEvidenceCount: evCounts?.Citizen ?? 0,
                DepartmentOperationalEvidenceCount: evCounts?.Operational ?? 0,
                ResolutionEvidenceCount: evCounts?.Resolution ?? 0,
                CreatedAtUtc: c.CreatedAtUtc,
                AssignedAtUtc: c.AssignedAtUtc,
                AcknowledgedAtUtc: c.AcknowledgedAtUtc,
                ResolutionSubmittedAtUtc: c.ResolutionSubmittedAtUtc,
                ReviewDeadlineUtc: c.ReviewDeadlineUtc,
                ClosedAtUtc: c.ClosedAtUtc,
                DisputedAtUtc: c.DisputedAtUtc,
                SupervisorDecisionAtUtc: c.SupervisorDecisionAtUtc,
                ReopenRequestedAtUtc: c.ReopenRequestedAtUtc,
                ReopenedAtUtc: c.ReopenedAtUtc,
                UpdatedAtUtc: c.UpdatedAtUtc,
                AckSlaStartedAtUtc: c.AckSlaStartedAtUtc,
                AckDeadlineUtc: c.AckDeadlineUtc,
                AckSlaMet: c.AckSlaMet,
                ResolutionSlaStartedAtUtc: c.ResolutionSlaStartedAtUtc,
                ResolutionSlaDeadlineUtc: c.ResolutionSlaDeadlineUtc,
                ResolutionSlaStoppedAtUtc: c.ResolutionSlaStoppedAtUtc,
                ResolutionSlaMet: c.ResolutionSlaMet,
                SlaPolicyVersion: c.SlaPolicyVersion,
                SlaPeriods: slaPeriodDtos,
                Events: complaintEvents ?? new List<AnonymizedLifecycleEventDto>()
            );
        }).ToList();

        var responseDto = new AnalyticsExtractResponseDto(
            SchemaVersion: CurrentSchemaVersion,
            ExtractedAtUtc: now,
            Page: request.Page,
            PageSize: effectivePageSize,
            TotalPages: totalPages,
            TotalComplaints: totalComplaints,
            ActiveSlaPolicy: slaDto,
            Departments: deptDtos,
            Categories: catDtos,
            Complaints: complaintDtos,
            SnapshotUpperBoundUtc: snapshotUpperBound,
            HasMore: hasMore,
            NextCursorUpdatedAtUtc: nextCursorUpdatedAtUtc,
            NextCursorCreatedAtUtc: nextCursorCreatedAtUtc,
            NextCursorPublicComplaintId: nextCursorPublicComplaintId,
            ExtractionMode: extractionMode
        );

        return WorkflowResult<AnalyticsExtractResponseDto>.Ok(responseDto);
    }

    private static DateTime? NormalizeToUtc(DateTime? value)
    {
        if (!value.HasValue)
        {
            return null;
        }

        var dt = value.Value;
        return dt.Kind switch
        {
            DateTimeKind.Utc => dt,
            DateTimeKind.Local => dt.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
        };
    }
}
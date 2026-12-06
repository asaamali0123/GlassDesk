using System.Text.RegularExpressions;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Services.Dsa;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.Extensions.Caching.Memory;
using MongoDB.Driver;

namespace GlassDesk.Web.Services.Implementations;

/// <summary>
/// Public Lookup Service integrated with DSA Component B (IPublicComplaintDictionaryCache).
/// Checks dictionary cache first for O(1) average lookup; falls back to MongoDB and populates cache.
/// </summary>
public class PublicLookupService : IPublicLookupService
{
    private readonly GlassDeskDbContext _context;
    private readonly IPublicComplaintDictionaryCache _dictionaryCache;
    private readonly IMemoryCache _memoryCache;
    private readonly TimeProvider _timeProvider;

    private const string GenericNotFoundMessage = "No complaint matching that Public Reference ID was found.";
    private const int MaxLookupsPerMinute = 30;
    private static readonly Regex PublicIdPattern = new(@"^GD-\d{8}-[2-9A-HJ-NP-Z]{4}$", RegexOptions.Compiled);

    public PublicLookupService(
        GlassDeskDbContext context,
        IPublicComplaintDictionaryCache dictionaryCache,
        IMemoryCache memoryCache,
        TimeProvider? timeProvider = null)
    {
        _context = context;
        _dictionaryCache = dictionaryCache;
        _memoryCache = memoryCache;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<WorkflowResult<PublicComplaintLookupDto>> LookupByPublicIdAsync(string publicComplaintId, string? clientIp = null)
    {
        if (!string.IsNullOrWhiteSpace(clientIp) && IsRateLimited(clientIp))
        {
            return WorkflowResult<PublicComplaintLookupDto>.Fail(
                "Too many public lookup requests from your address. Please wait a minute and try again.");
        }

        var normalizedId = publicComplaintId?.Trim().ToUpperInvariant() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedId) || !PublicIdPattern.IsMatch(normalizedId))
        {
            return WorkflowResult<PublicComplaintLookupDto>.Fail(GenericNotFoundMessage);
        }

        // 1. DSA Component B: Check Dictionary Cache first O(1) average lookup
        if (_dictionaryCache.TryGet(normalizedId, out var cachedDto) && cachedDto != null)
        {
            return WorkflowResult<PublicComplaintLookupDto>.Ok(cachedDto);
        }

        // 2. Fallback to MongoDB authoritative source of truth
        var complaint = await _context.Complaints
            .Find(c => c.PublicComplaintId == normalizedId)
            .FirstOrDefaultAsync();

        if (complaint == null)
        {
            return WorkflowResult<PublicComplaintLookupDto>.Fail(GenericNotFoundMessage);
        }

        var rawActions = await _context.ComplaintActions
            .Find(a => a.ComplaintId == complaint.Id)
            .SortBy(a => a.TimestampUtc)
            .ToListAsync();

        var safeTimeline = rawActions.Select(ToSafePublicTimelineEntry).ToList();

        var dto = new PublicComplaintLookupDto(
            PublicComplaintId: complaint.PublicComplaintId,
            Title: complaint.Title,
            CategoryName: complaint.CategoryName,
            ApproximateArea: complaint.ApproximateArea,
            Status: complaint.Status,
            OfficialPriority: complaint.OfficialPriority,
            AssignedDepartmentName: complaint.AssignedDepartmentName,
            CreatedAtUtc: complaint.CreatedAtUtc,
            UpdatedAtUtc: complaint.UpdatedAtUtc,
            Timeline: safeTimeline);

        // 3. Populate Dictionary Cache
        _dictionaryCache.Set(dto);

        return WorkflowResult<PublicComplaintLookupDto>.Ok(dto);
    }

    private static PublicTimelineEntryDto ToSafePublicTimelineEntry(ComplaintAction action)
    {
        var safeSummary = action.ActionType switch
        {
            "Submission" => "Complaint submitted and registered for verification.",
            "Verification & Routing" => action.PublicSummary,
            "Department Acknowledgment" => action.PublicSummary,
            "Progress Update" => "Operational progress update recorded by the assigned department.",
            "Evidence Uploaded" => "Supporting documentation recorded.",
            "Evidence Removed" => "Supporting documentation updated.",
            "Department Transfer" => action.PublicSummary,
            "Resolution Submitted" => "Department submitted resolution claim. Citizen review window active.",
            "Resolution Accepted" => "Resolution confirmed by citizen. Complaint closed.",
            "Resolution Disputed" => "Resolution disputed. Escalated for supervisory review.",
            "Auto-Closed (No Citizen Response)" => "Closed automatically after the 7-day citizen review window elapsed.",
            "Dispute Approved (Reopened for Rework)" => "Supervisory review reopened complaint for department rework.",
            "Dispute Rejected (Resolution Upheld)" => "Supervisory review upheld the department's resolution.",
            "Reopening Requested" => "Reopening request submitted for supervisory review.",
            "Reopening Approved" => "Reopening request approved. Returned to assigned department.",
            "Reopening Rejected" => "Reopening request reviewed and declined.",
            "Citizen Feedback Submitted" => "Resolution feedback recorded.",
            _ => $"Workflow status updated to {action.ToStatus}."
        };

        return new PublicTimelineEntryDto(
            ActionType: action.ActionType,
            ToStatus: action.ToStatus,
            PublicSummary: safeSummary,
            TimestampUtc: action.TimestampUtc);
    }

    private bool IsRateLimited(string clientIp)
    {
        var minuteBucket = _timeProvider.GetUtcNow().UtcDateTime.ToString("yyyyMMddHHmm");
        var key = $"pub_lookup_rl_{clientIp}_{minuteBucket}";
        var count = (_memoryCache.Get<int?>(key) ?? 0) + 1;
        _memoryCache.Set(key, count, TimeSpan.FromMinutes(2));
        return count > MaxLookupsPerMinute;
    }
}
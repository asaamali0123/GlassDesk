using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Services.Interfaces;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Services.Implementations;

public class SlaService : ISlaService
{
    private readonly GlassDeskDbContext _context;
    private readonly INotificationService? _notificationService;
    private readonly ISystemAuditService? _systemAuditService;
    private readonly ILogger<SlaService> _logger;
    private readonly TimeProvider _timeProvider;

    private static readonly ComplaintStatus[] AckPendingStatuses =
    {
        ComplaintStatus.VerifiedAssigned,
        ComplaintStatus.Transferred,
        ComplaintStatus.Reopened
    };

    private static readonly ComplaintStatus[] ActiveResolutionSlaStatuses =
    {
        ComplaintStatus.VerifiedAssigned,
        ComplaintStatus.Transferred,
        ComplaintStatus.Reopened,
        ComplaintStatus.InProgress
    };

    public SlaService(
        GlassDeskDbContext context,
        ILogger<SlaService> logger,
        INotificationService? notificationService = null,
        ISystemAuditService? systemAuditService = null,
        TimeProvider? timeProvider = null)
    {
        _context = context;
        _logger = logger;
        _notificationService = notificationService;
        _systemAuditService = systemAuditService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<SlaSettings> GetActivePolicyAsync()
    {
        var policy = await _context.SlaSettings
            .Find(s => s.PolicyKey == "default")
            .FirstOrDefaultAsync();

        if (policy != null)
        {
            return policy;
        }

        var defaultPolicy = new SlaSettings
        {
            Id = ObjectId.GenerateNewId().ToString(),
            PolicyKey = "default",
            Version = 1,
            CriticalAckHours = 2,
            CriticalResolutionHours = 24,
            HighAckHours = 4,
            HighResolutionHours = 48,
            NormalAckHours = 8,
            NormalResolutionHours = 120,
            LowAckHours = 24,
            LowResolutionHours = 240,
            UpdatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
            UpdatedByName = "Default Fallback"
        };

        try
        {
            await _context.SlaSettings.InsertOneAsync(defaultPolicy);
            return defaultPolicy;
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return await _context.SlaSettings.Find(s => s.PolicyKey == "default").FirstOrDefaultAsync()
                   ?? defaultPolicy;
        }
    }

    public async Task<WorkflowResult<SlaSettings>> UpdatePolicyAsync(UpdateSlaSettingsInput input, ClaimsPrincipal adminUser)
    {
        if (!adminUser.IsInRole(UserRole.Administrator.ToString()))
        {
            return WorkflowResult<SlaSettings>.Fail("Unauthorized: Only Administrators may modify SLA target settings.");
        }

        if (!ValidateTargetPair("Critical", input.CriticalAckHours, input.CriticalResolutionHours, out var err) ||
            !ValidateTargetPair("High", input.HighAckHours, input.HighResolutionHours, out err) ||
            !ValidateTargetPair("Normal", input.NormalAckHours, input.NormalResolutionHours, out err) ||
            !ValidateTargetPair("Low", input.LowAckHours, input.LowResolutionHours, out err))
        {
            return WorkflowResult<SlaSettings>.Fail(err!);
        }

        var current = await GetActivePolicyAsync();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var adminId = adminUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var adminName = adminUser.Identity?.Name ?? "Administrator";

        var nextVersion = current.Version + 1;
        var update = Builders<SlaSettings>.Update
            .Set(s => s.Version, nextVersion)
            .Set(s => s.CriticalAckHours, input.CriticalAckHours)
            .Set(s => s.CriticalResolutionHours, input.CriticalResolutionHours)
            .Set(s => s.HighAckHours, input.HighAckHours)
            .Set(s => s.HighResolutionHours, input.HighResolutionHours)
            .Set(s => s.NormalAckHours, input.NormalAckHours)
            .Set(s => s.NormalResolutionHours, input.NormalResolutionHours)
            .Set(s => s.LowAckHours, input.LowAckHours)
            .Set(s => s.LowResolutionHours, input.LowResolutionHours)
            .Set(s => s.UpdatedAtUtc, now)
            .Set(s => s.UpdatedByUserId, adminId)
            .Set(s => s.UpdatedByName, adminName);

        var result = await _context.SlaSettings.UpdateOneAsync(
            s => s.PolicyKey == "default" && s.Version == current.Version,
            update);

        if (result.ModifiedCount == 0)
        {
            return WorkflowResult<SlaSettings>.Fail("SLA settings were modified concurrently. Please reload and try again.");
        }

        var updated = await GetActivePolicyAsync();

        if (_systemAuditService != null)
        {
            var details =
                $"Prev v{current.Version} [Crit:{current.CriticalAckHours}h/{current.CriticalResolutionHours}h, High:{current.HighAckHours}h/{current.HighResolutionHours}h, Norm:{current.NormalAckHours}h/{current.NormalResolutionHours}h, Low:{current.LowAckHours}h/{current.LowResolutionHours}h] -> " +
                $"New v{updated.Version} [Crit:{updated.CriticalAckHours}h/{updated.CriticalResolutionHours}h, High:{updated.HighAckHours}h/{updated.HighResolutionHours}h, Norm:{updated.NormalAckHours}h/{updated.NormalResolutionHours}h, Low:{updated.LowAckHours}h/{updated.LowResolutionHours}h]";

            await _systemAuditService.LogAsync(
                "SlaSettingsUpdated",
                adminUser,
                "SlaSettings",
                updated.Id,
                $"SLA Policy v{updated.Version}",
                $"Administrator updated SLA targets to policy version {updated.Version}.",
                details);
        }

        return WorkflowResult<SlaSettings>.Ok(updated);
    }

    public (DateTime AckDeadlineUtc, DateTime ResolutionDeadlineUtc, List<SlaPeriodRecord> Periods) BuildInitialAssignmentSla(
        string departmentId,
        string departmentName,
        PriorityLevel priority,
        SlaSettings policy,
        DateTime assignedAtUtc)
    {
        var (ackHours, resHours) = policy.GetTargetsForPriority(priority);
        var ackDeadline = assignedAtUtc.AddHours(ackHours);
        var resDeadline = assignedAtUtc.AddHours(resHours);

        var periods = new List<SlaPeriodRecord>
        {
            new()
            {
                PeriodId = Guid.NewGuid().ToString("N"),
                CycleNumber = 0,
                PeriodType = "Acknowledgment",
                TriggerAction = "Verification & Routing",
                DepartmentId = departmentId,
                DepartmentName = departmentName,
                Priority = priority,
                TargetHours = ackHours,
                PolicyVersion = policy.Version,
                StartedAtUtc = assignedAtUtc,
                DeadlineUtc = ackDeadline
            },
            new()
            {
                PeriodId = Guid.NewGuid().ToString("N"),
                CycleNumber = 0,
                PeriodType = "Resolution",
                TriggerAction = "Verification & Routing",
                DepartmentId = departmentId,
                DepartmentName = departmentName,
                Priority = priority,
                TargetHours = resHours,
                PolicyVersion = policy.Version,
                StartedAtUtc = assignedAtUtc,
                DeadlineUtc = resDeadline
            }
        };

        return (ackDeadline, resDeadline, periods);
    }

    public (List<SlaPeriodRecord> UpdatedPeriods, bool AckMet) CloseActiveAcknowledgmentPeriod(
        IEnumerable<SlaPeriodRecord>? existingPeriods,
        DateTime acknowledgedAtUtc)
    {
        var periods = ClonePeriods(existingPeriods);
        var activeAck = periods.LastOrDefault(p => p.PeriodType == "Acknowledgment" && p.CompletedAtUtc == null);

        if (activeAck == null)
        {
            return (periods, true);
        }

        var met = acknowledgedAtUtc <= activeAck.DeadlineUtc;
        activeAck.CompletedAtUtc = acknowledgedAtUtc;
        activeAck.MetSla = met;
        activeAck.Outcome = met ? "Met" : "Breached";

        return (periods, met);
    }

    public (List<SlaPeriodRecord> UpdatedPeriods, DateTime NewAckDeadlineUtc) ApplyTransferAcknowledgmentReset(
        IEnumerable<SlaPeriodRecord>? existingPeriods,
        string destinationDepartmentId,
        string destinationDepartmentName,
        PriorityLevel priority,
        SlaSettings policy,
        DateTime transferredAtUtc)
    {
        var periods = ClonePeriods(existingPeriods);

        // Close any open prior acknowledgment cycle without erasing history
        var openAck = periods.LastOrDefault(p => p.PeriodType == "Acknowledgment" && p.CompletedAtUtc == null);
        if (openAck != null)
        {
            var onTime = transferredAtUtc <= openAck.DeadlineUtc;
            openAck.CompletedAtUtc = transferredAtUtc;
            openAck.MetSla = onTime;
            openAck.Outcome = onTime ? "TransferredOnTime" : "TransferredOverdue";
        }

        var nextAckCycle = periods.Count(p => p.PeriodType == "Acknowledgment");
        var (ackHours, _) = policy.GetTargetsForPriority(priority);
        var newAckDeadline = transferredAtUtc.AddHours(ackHours);

        periods.Add(new SlaPeriodRecord
        {
            PeriodId = Guid.NewGuid().ToString("N"),
            CycleNumber = nextAckCycle,
            PeriodType = "Acknowledgment",
            TriggerAction = "Department Transfer",
            DepartmentId = destinationDepartmentId,
            DepartmentName = destinationDepartmentName,
            Priority = priority,
            TargetHours = ackHours,
            PolicyVersion = policy.Version,
            StartedAtUtc = transferredAtUtc,
            DeadlineUtc = newAckDeadline
        });

        // Resolution SLA period is intentionally preserved untouched across transfers
        return (periods, newAckDeadline);
    }

    public (List<SlaPeriodRecord> UpdatedPeriods, bool ResolutionMet) CloseActiveResolutionPeriod(
        IEnumerable<SlaPeriodRecord>? existingPeriods,
        DateTime resolutionSubmittedAtUtc)
    {
        var periods = ClonePeriods(existingPeriods);
        var activeRes = periods.LastOrDefault(p => p.PeriodType == "Resolution" && p.CompletedAtUtc == null);

        if (activeRes == null)
        {
            return (periods, true);
        }

        var met = resolutionSubmittedAtUtc <= activeRes.DeadlineUtc;
        activeRes.CompletedAtUtc = resolutionSubmittedAtUtc;
        activeRes.MetSla = met;
        activeRes.Outcome = met ? "Met" : "Breached";

        return (periods, met);
    }

    public (List<SlaPeriodRecord> UpdatedPeriods, DateTime NewAckDeadlineUtc, DateTime NewResolutionDeadlineUtc) ApplyReopenSlaReset(
        IEnumerable<SlaPeriodRecord>? existingPeriods,
        string? departmentId,
        string? departmentName,
        PriorityLevel priority,
        SlaSettings policy,
        DateTime reopenedAtUtc,
        string triggerAction)
    {
        var periods = ClonePeriods(existingPeriods);

        // Close any lingering open cycles safely while preserving all historical cycles
        foreach (var open in periods.Where(p => p.CompletedAtUtc == null))
        {
            var onTime = reopenedAtUtc <= open.DeadlineUtc;
            open.CompletedAtUtc = reopenedAtUtc;
            open.MetSla = onTime;
            open.Outcome = onTime ? "ClosedOnReopen" : "BreachedBeforeReopen";
        }

        var nextCycle = Math.Max(
            periods.Count(p => p.PeriodType == "Acknowledgment"),
            periods.Count(p => p.PeriodType == "Resolution"));

        var (ackHours, resHours) = policy.GetTargetsForPriority(priority);
        var newAckDeadline = reopenedAtUtc.AddHours(ackHours);
        var newResDeadline = reopenedAtUtc.AddHours(resHours);

        periods.Add(new SlaPeriodRecord
        {
            PeriodId = Guid.NewGuid().ToString("N"),
            CycleNumber = nextCycle,
            PeriodType = "Acknowledgment",
            TriggerAction = triggerAction,
            DepartmentId = departmentId,
            DepartmentName = departmentName,
            Priority = priority,
            TargetHours = ackHours,
            PolicyVersion = policy.Version,
            StartedAtUtc = reopenedAtUtc,
            DeadlineUtc = newAckDeadline
        });

        periods.Add(new SlaPeriodRecord
        {
            PeriodId = Guid.NewGuid().ToString("N"),
            CycleNumber = nextCycle,
            PeriodType = "Resolution",
            TriggerAction = triggerAction,
            DepartmentId = departmentId,
            DepartmentName = departmentName,
            Priority = priority,
            TargetHours = resHours,
            PolicyVersion = policy.Version,
            StartedAtUtc = reopenedAtUtc,
            DeadlineUtc = newResDeadline
        });

        return (periods, newAckDeadline, newResDeadline);
    }

    public bool IsAckOverdue(Complaint complaint, DateTime utcNow)
    {
        return AckPendingStatuses.Contains(complaint.Status)
               && complaint.AckDeadlineUtc.HasValue
               && complaint.AckDeadlineUtc.Value <= utcNow;
    }

    public bool IsResolutionOverdue(Complaint complaint, DateTime utcNow)
    {
        return ActiveResolutionSlaStatuses.Contains(complaint.Status)
               && !complaint.ResolutionSlaStoppedAtUtc.HasValue
               && complaint.ResolutionSlaDeadlineUtc.HasValue
               && complaint.ResolutionSlaDeadlineUtc.Value <= utcNow;
    }

    public async Task<int> ProcessOverdueSlasAsync(CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var alertsTriggered = 0;

        // 1. Acknowledgment SLA overdue candidates
        var ackCandidates = await _context.Complaints
            .Find(c => (c.Status == ComplaintStatus.VerifiedAssigned ||
                        c.Status == ComplaintStatus.Transferred ||
                        c.Status == ComplaintStatus.Reopened)
                       && c.AckDeadlineUtc != null
                       && c.AckDeadlineUtc <= now)
            .ToListAsync(cancellationToken);

        foreach (var complaint in ackCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var activeAck = complaint.SlaPeriods.LastOrDefault(p =>
                p.PeriodType == "Acknowledgment" &&
                p.CompletedAtUtc == null &&
                p.DeadlineUtc <= now &&
                p.OverdueFlaggedAtUtc == null);

            if (activeAck == null)
            {
                continue;
            }

            if (await TryFlagPeriodOverdueAndNotifyAsync(complaint, activeAck, "Acknowledgment", now, cancellationToken))
            {
                alertsTriggered++;
            }
        }

        // 2. Resolution SLA overdue candidates (stopped once ResolutionSubmittedAtUtc is stamped)
        var resCandidates = await _context.Complaints
            .Find(c => (c.Status == ComplaintStatus.VerifiedAssigned ||
                        c.Status == ComplaintStatus.Transferred ||
                        c.Status == ComplaintStatus.Reopened ||
                        c.Status == ComplaintStatus.InProgress)
                       && c.ResolutionSlaStoppedAtUtc == null
                       && c.ResolutionSlaDeadlineUtc != null
                       && c.ResolutionSlaDeadlineUtc <= now)
            .ToListAsync(cancellationToken);

        foreach (var complaint in resCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var activeRes = complaint.SlaPeriods.LastOrDefault(p =>
                p.PeriodType == "Resolution" &&
                p.CompletedAtUtc == null &&
                p.DeadlineUtc <= now &&
                p.OverdueFlaggedAtUtc == null);

            if (activeRes == null)
            {
                continue;
            }

            if (await TryFlagPeriodOverdueAndNotifyAsync(complaint, activeRes, "Resolution", now, cancellationToken))
            {
                alertsTriggered++;
            }
        }

        return alertsTriggered;
    }

    private async Task<bool> TryFlagPeriodOverdueAndNotifyAsync(
        Complaint complaint,
        SlaPeriodRecord period,
        string slaType,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var filter = Builders<Complaint>.Filter.And(
            Builders<Complaint>.Filter.Eq(c => c.Id, complaint.Id),
            Builders<Complaint>.Filter.ElemMatch(c => c.SlaPeriods, p =>
                p.PeriodId == period.PeriodId &&
                p.CompletedAtUtc == null &&
                p.OverdueFlaggedAtUtc == null));

        var update = Builders<Complaint>.Update.Set("SlaPeriods.$.OverdueFlaggedAtUtc", now);
        var casResult = await _context.Complaints.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);

        if (casResult.ModifiedCount == 0)
        {
            return false;
        }

        if (_notificationService != null)
        {
            try
            {
                await _notificationService.CreateSlaOverdueNotificationsAsync(
                    complaint,
                    slaType,
                    period.DeadlineUtc,
                    $"sla_overdue:{slaType.ToLowerInvariant()}:{complaint.Id}:{period.PeriodId}");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Flagged overdue {SlaType} SLA for {PublicId}, but notification dispatch failed.",
                    slaType, complaint.PublicComplaintId);
            }
        }

        return true;
    }

    private static bool ValidateTargetPair(string label, int ackHours, int resHours, out string? error)
    {
        if (ackHours < 1 || ackHours > 720)
        {
            error = $"Validation error: {label} Acknowledgment SLA must be between 1 and 720 hours.";
            return false;
        }

        if (resHours < ackHours || resHours > 2160)
        {
            error = $"Validation error: {label} Resolution SLA must be at least {ackHours} hours and cannot exceed 2160 hours (90 days).";
            return false;
        }

        error = null;
        return true;
    }

    private static List<SlaPeriodRecord> ClonePeriods(IEnumerable<SlaPeriodRecord>? source)
    {
        if (source == null)
        {
            return new List<SlaPeriodRecord>();
        }

        return source.Select(p => new SlaPeriodRecord
        {
            PeriodId = p.PeriodId,
            CycleNumber = p.CycleNumber,
            PeriodType = p.PeriodType,
            TriggerAction = p.TriggerAction,
            DepartmentId = p.DepartmentId,
            DepartmentName = p.DepartmentName,
            Priority = p.Priority,
            TargetHours = p.TargetHours,
            PolicyVersion = p.PolicyVersion,
            StartedAtUtc = p.StartedAtUtc,
            DeadlineUtc = p.DeadlineUtc,
            CompletedAtUtc = p.CompletedAtUtc,
            Outcome = p.Outcome,
            MetSla = p.MetSla,
            OverdueFlaggedAtUtc = p.OverdueFlaggedAtUtc
        }).ToList();
    }
}
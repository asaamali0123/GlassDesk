using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Services.Dsa;

/// <summary>
/// Composite deterministic comparison key for complaint prioritization.
/// Implements IComparable for Min-Heap: smaller key = higher operational urgency.
///
/// Ordering Invariants:
/// 1. OfficialPriority Descending (Critical [4] before Low [1])
/// 2. Effective Active SLA Deadline Ascending (Earlier deadline = more urgent)
/// 3. CreatedAtUtc Ascending (Earlier submission = waiting longer)
/// 4. PublicComplaintId Ascending (Deterministic ordinal tie-breaker)
/// </summary>
public readonly struct ComplaintPriorityKey : IComparable<ComplaintPriorityKey>
{
    public PriorityLevel Priority { get; }
    public DateTime EffectiveSlaDeadlineUtc { get; }
    public DateTime CreatedAtUtc { get; }
    public string PublicComplaintId { get; }

    public ComplaintPriorityKey(
        PriorityLevel priority,
        DateTime effectiveSlaDeadlineUtc,
        DateTime createdAtUtc,
        string publicComplaintId)
    {
        Priority = priority;
        EffectiveSlaDeadlineUtc = effectiveSlaDeadlineUtc;
        CreatedAtUtc = createdAtUtc;
        PublicComplaintId = publicComplaintId ?? string.Empty;
    }

    public static ComplaintPriorityKey FromComplaint(Complaint complaint)
    {
        var priority = complaint.OfficialPriority ?? PriorityLevel.Low;

        DateTime effectiveDeadline = DateTime.MaxValue;
        if (complaint.Status == ComplaintStatus.VerifiedAssigned ||
            complaint.Status == ComplaintStatus.Transferred ||
            complaint.Status == ComplaintStatus.Reopened)
        {
            effectiveDeadline = complaint.AckDeadlineUtc ?? DateTime.MaxValue;
        }
        else if (complaint.Status == ComplaintStatus.InProgress)
        {
            effectiveDeadline = complaint.ResolutionSlaDeadlineUtc ?? DateTime.MaxValue;
        }

        return new ComplaintPriorityKey(priority, effectiveDeadline, complaint.CreatedAtUtc, complaint.PublicComplaintId);
    }

    public int CompareTo(ComplaintPriorityKey other)
    {
        // 1. OfficialPriority DESCENDING
        int priorityComparison = ((int)other.Priority).CompareTo((int)Priority);
        if (priorityComparison != 0)
        {
            return priorityComparison;
        }

        // 2. Effective SLA Deadline ASCENDING
        int deadlineComparison = EffectiveSlaDeadlineUtc.CompareTo(other.EffectiveSlaDeadlineUtc);
        if (deadlineComparison != 0)
        {
            return deadlineComparison;
        }

        // 3. CreatedAtUtc ASCENDING
        int createdComparison = CreatedAtUtc.CompareTo(other.CreatedAtUtc);
        if (createdComparison != 0)
        {
            return createdComparison;
        }

        // 4. PublicComplaintId ASCENDING
        return string.Compare(PublicComplaintId, other.PublicComplaintId, StringComparison.Ordinal);
    }
}

public interface IComplaintPriorityQueue
{
    int Count { get; }
    bool IsEmpty { get; }
    void Enqueue(Complaint complaint);
    Complaint Peek();
    Complaint Dequeue();
    List<Complaint> ToOrderedList();
}

public class ComplaintPriorityQueue : IComplaintPriorityQueue
{
    private readonly CustomBinaryHeap<Complaint, ComplaintPriorityKey> _heap;

    public int Count => _heap.Count;
    public bool IsEmpty => _heap.IsEmpty;

    public ComplaintPriorityQueue()
    {
        _heap = new CustomBinaryHeap<Complaint, ComplaintPriorityKey>();
    }

    private ComplaintPriorityQueue(CustomBinaryHeap<Complaint, ComplaintPriorityKey> prebuiltHeap)
    {
        _heap = prebuiltHeap;
    }

    public static ComplaintPriorityQueue FromComplaints(IEnumerable<Complaint> complaints)
    {
        var nodes = complaints.Select(c => (Element: c, Priority: ComplaintPriorityKey.FromComplaint(c)));
        var customHeap = CustomBinaryHeap<Complaint, ComplaintPriorityKey>.BuildHeap(nodes);
        return new ComplaintPriorityQueue(customHeap);
    }

    public void Enqueue(Complaint complaint)
    {
        ArgumentNullException.ThrowIfNull(complaint);
        _heap.Insert(complaint, ComplaintPriorityKey.FromComplaint(complaint));
    }

    public Complaint Peek()
    {
        return _heap.Peek();
    }

    public Complaint Dequeue()
    {
        return _heap.ExtractMin();
    }

    public List<Complaint> ToOrderedList()
    {
        return _heap.Clone().ExtractAllInOrder();
    }
}
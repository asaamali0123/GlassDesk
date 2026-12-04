namespace GlassDesk.Web.Domain.Enums;

public enum UserRole
{
    Citizen = 1,
    VerificationOfficer = 2,
    DepartmentOfficer = 3,
    Supervisor = 4,
    Administrator = 5
}

public enum PriorityLevel
{
    Low = 1,
    Normal = 2,
    High = 3,
    Critical = 4
}

public enum UrgencyLevel
{
    Low = 1,
    Normal = 2,
    High = 3
}

public enum ComplaintStatus
{
    Submitted = 1,
    UnderVerification = 2,
    AwaitingCitizenInformation = 3,
    VerifiedAssigned = 4,
    AcknowledgmentPending = 5,
    InProgress = 6,
    Transferred = 7,
    AwaitingCitizenReview = 8,
    Disputed = 9,
    ResolvedCitizenConfirmed = 10,
    ClosedNoCitizenResponse = 11,
    ReopeningRequested = 12,
    Reopened = 13,
    CancelledOrRejected = 14,
    ResolvedSupervisorUpheld = 15
}

public enum EvidenceType
{
    CitizenInitial = 1,
    CitizenFollowUp = 2,
    DepartmentOperational = 3,
    ResolutionEvidence = 4
}
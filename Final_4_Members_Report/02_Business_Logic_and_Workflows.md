# 02 — Business Logic and Workflows

## 1. Verified Complaint Lifecycle State Machine

```mermaid
stateDiagram-v2
    [*] --> Submitted : Citizen submits complaint
    Submitted --> VerifiedAssigned : Verification Officer assigns dept & priority
    Submitted --> Rejected : Verification Officer rejects
    VerifiedAssigned --> InProgress : Dept Officer acknowledges
    VerifiedAssigned --> Transferred : Peer dept transfer
    InProgress --> Transferred : Peer dept transfer
    Transferred --> InProgress : Destination Dept Officer acknowledges
    InProgress --> AwaitingCitizenReview : Dept Officer submits resolution + evidence
    AwaitingCitizenReview --> ResolvedCitizenConfirmed : Citizen confirms (1-5★ feedback)
    AwaitingCitizenReview --> ClosedNoCitizenResponse : 7-day review window expires
    AwaitingCitizenReview --> Disputed : Citizen disputes resolution
    Disputed --> ResolvedSupervisorUpheld : Supervisor rejects dispute
    Disputed --> Reopened : Supervisor approves dispute
    ResolvedCitizenConfirmed --> Reopened : Supervisor approves reopening
    ClosedNoCitizenResponse --> Reopened : Supervisor approves reopening
    ResolvedSupervisorUpheld --> Reopened : Supervisor approves reopening
    Reopened --> InProgress : Dept Officer acknowledges rework
```

## 2. Core Workflows & Rules
- **Public ID Generation (`PublicIdGenerator.cs`):** Format `GD-YYYYMMDD-XXXX`, enforced unique via MongoDB index `ux_complaints_public_id`.
- **Verification & Duplicate Suggestions (`VerificationController.cs`):** Verification Officers inspect advisory similarity suggestions (`ComplaintSimilarityEngine`) and assign department + official priority. Complaints are **never** auto-rejected.
- **Department Acknowledgment & Progress (`DepartmentController.cs`, `ComplaintWorkflowService.cs`):** Atomic compare-and-swap update ensures `VerifiedAssigned`/`Transferred`/`Reopened` → `InProgress`. `InternalNotes` are stored separately from `PublicSummary`.
- **Direct Peer Transfer (`ComplaintWorkflowService.cs`):** Transfers allowed from `VerifiedAssigned` or `InProgress` with mandatory reason; sets status to `Transferred` and resets acknowledgment SLA. Receiving-department rejection/return is **not** implemented as a separate status; receiving officers acknowledge (`Transferred` → `InProgress`) and may transfer onward if needed.
- **Resolution & 7-Day Review (`ReviewDeadlineBackgroundService.cs`):** Resolution requires `ResolutionEvidence`. Citizens have 7 calendar days to confirm (with optional 1–5★ rating) or dispute; otherwise the background worker atomically closes as `ClosedNoCitizenResponse`.

# 09 — SLA, Priority and Deadline Rules

## 1. Default SLA Policy (`DatabaseSeeder.cs` — `SlaSettings` v1)

| Official Priority | Acknowledgment SLA | Resolution SLA |
|---|---:|---:|
| **Critical** | 2 hours | 24 hours |
| **High** | 4 hours | 48 hours |
| **Normal** | 8 hours | 120 hours |
| **Low** | 24 hours | 240 hours |

## 2. Clock Lifecycle & Overdue Detection
- **Acknowledgment Clock:** Starts on assignment (`VerifiedAssigned`), transfer (`Transferred`), or reopening (`Reopened`). Stops when Department Officer acknowledges (`InProgress`).
- **Resolution Clock:** Active while `InProgress`; stops upon resolution submission (`AwaitingCitizenReview`).
- **Priority Queue Integration:** `ComplaintPriorityKey` ranks complaints by `OfficialPriority` descending, then effective active SLA deadline ascending.
- **Predictive Alignment:** Delay-risk model evaluates pre-resolution complaints and separates **Already Overdue** from **Predicted At-Risk (Before Deadline)** (`<35%` Low, `35%–<70%` Medium, `>=70%` High).

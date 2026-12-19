# 15 — Final Audit Findings and Limitations

| ID | Severity | Area | Finding / Limitation |
|---|---|---|---|
| **AUD-01** | **Informational** | Browser Visual QA | Live browser rendering (Light/Dark, Urdu RTL, Chart.js) was not executed in this read-only documentation task. |
| **AUD-02** | **Medium** | Predictive ML | Synthetic-trained models carry honest baseline limitations on small/synthetic histories and remain strictly advisory. |
| **AUD-03** | **Low** | Python Dependencies | `joblib` emits NumPy 2.5 `DeprecationWarning`s during artifact unpickling. |
| **AUD-04** | **Informational** | Transfer Workflow | Receiving-department rejection/return is not a separate status; receiving officers acknowledge (`Transferred` → `InProgress`) and may transfer onward. |
| **AUD-05** | **Informational** | Branch Divergence | `main` (`d1d5e0a`) contains an additional DSA file `DepartmentTransferGraph.cs` not yet merged into `final-4-members-report` (`64eb475`). |
| **AUD-06** | **Low** | `ComplaintPriorityQueue` | Does not support in-place `DecreaseKey`; priority keys are evaluated at insertion time, requiring queue rebuild on dynamic SLA updates. |
| **AUD-07** | **Low** | `PublicComplaintDictionaryCache` | Uses lazy expiration on `TryGet` rather than a background eviction timer, so unread expired entries remain in memory until accessed or cleared. |

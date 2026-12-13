# 15 — Final Audit Findings and Limitations

| ID | Severity | Area | Finding / Limitation |
|---|---|---|---|
| **AUD-01** | **Informational** | Browser Visual QA | Live browser rendering (Light/Dark, Urdu RTL, Chart.js) was not executed in this read-only documentation task. |
| **AUD-02** | **Medium** | Predictive ML | Synthetic-trained models carry honest baseline limitations on small/synthetic histories and remain strictly advisory. |
| **AUD-03** | **Low** | Python Dependencies | `joblib` emits NumPy 2.5 `DeprecationWarning`s during artifact unpickling. |
| **AUD-04** | **Informational** | Transfer Workflow | Receiving-department rejection/return is not a separate status; receiving officers acknowledge (`Transferred` → `InProgress`) and may transfer onward. |

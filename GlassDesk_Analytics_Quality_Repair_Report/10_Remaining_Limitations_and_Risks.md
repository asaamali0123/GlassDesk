# 10 — Remaining Limitations and Risks

1. **Live Browser Visual QA:** Not executed in a live browser; manual walkthrough across all 5 roles is recommended before final evaluation.
2. **ML Model Baselines:** Synthetic-trained models carry honest evaluation limitations on small/synthetic histories and remain strictly advisory.
3. **Python Upstream Warnings:** `joblib/numpy_pickle.py:188` emits NumPy 2.5 `DeprecationWarning`s during artifact unpickling.

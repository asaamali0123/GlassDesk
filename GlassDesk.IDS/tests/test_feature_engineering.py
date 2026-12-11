from __future__ import annotations

from datetime import datetime, timedelta, timezone
from typing import Any

import numpy as np
import pandas as pd
import pytest

from app.core.config import get_settings
from app.services.feature_transformer import (
    CATEGORICAL_INPUT_FEATURES,
    NUMERIC_INPUT_FEATURES,
    PROHIBITED_LEAKAGE_COLUMNS,
    DataReadinessChecker,
    FeaturePipelineError,
    FeatureTransformer,
    LeakageViolationError,
    ProvenanceViolationError,
    determine_delay_labels,
    validate_no_leakage_or_pii,
)
from app.services.time_splitter import TimeAwareSplitter, TimeSplitConfig


def _make_row(
    idx: int,
    *,
    created_at: datetime | str,
    dept_id: str = "syn_dept_ws",
    cat_id: str = "syn_cat_04",
    area: str = "Gulberg III",
    priority: float | None = 2.0,
    is_synthetic: bool = True,
    breached: bool | None = False,
    ack_hours: float | None = 2.0,
    initial_ack_delay_hours: float | None = None,
    transfer_count: int | None = None,
    reopen_count: int | None = None,
) -> dict[str, Any]:
    if isinstance(created_at, str):
        created_dt = pd.to_datetime(created_at, utc=True).to_pydatetime()
        created_str = created_at
    else:
        created_dt = created_at
        created_str = created_at.isoformat()

    assigned = created_dt + timedelta(hours=1)
    acked = assigned + timedelta(hours=ack_hours) if ack_hours is not None else None
    res_deadline = assigned + timedelta(hours=120)
    if breached is True:
        res_submitted = res_deadline + timedelta(hours=12)
        sla_met = False
    elif breached is False:
        res_submitted = assigned + timedelta(hours=24)
        sla_met = True
    else:
        res_submitted = None
        sla_met = None

    closed = (res_submitted + timedelta(days=2)) if res_submitted is not None else None
    t_cnt = transfer_count if transfer_count is not None else (idx % 3)
    r_cnt = reopen_count if reopen_count is not None else (1 if idx % 10 == 0 else 0)
    init_ack = (
        initial_ack_delay_hours
        if initial_ack_delay_hours is not None
        else (ack_hours if t_cnt == 0 else None)
    )

    return {
        "source_dataset": "synthetic_v2" if is_synthetic else "glassdesk_real",
        "is_synthetic": is_synthetic,
        "schema_version": "2.0.0" if is_synthetic else "1.0.0",
        "public_complaint_id": f"GD-20260101-{idx:04d}",
        "category_id": cat_id,
        "category_name": "Test Category",
        "assigned_department_id": dept_id,
        "assigned_department_name": "Water and Sanitation",
        "approximate_area": area,
        "citizen_urgency": 2,
        "official_priority": priority,
        "status": 10 if closed else 6,
        "transfer_count": t_cnt,
        "reopen_count": r_cnt,
        "dispute_count": 0,
        "has_citizen_feedback": closed is not None,
        "citizen_rating": 4 if closed is not None else None,
        "citizen_evidence_count": 1,
        "department_operational_evidence_count": 0,
        "resolution_evidence_count": 1 if res_submitted else 0,
        "created_at_utc": created_str,
        "assigned_at_utc": assigned.isoformat(),
        "acknowledged_at_utc": acked.isoformat() if acked else None,
        "resolution_submitted_at_utc": res_submitted.isoformat() if res_submitted else None,
        "review_deadline_utc": None,
        "closed_at_utc": closed.isoformat() if closed else None,
        "disputed_at_utc": None,
        "supervisor_decision_at_utc": None,
        "reopen_requested_at_utc": None,
        "reopened_at_utc": None,
        "updated_at_utc": (closed or acked or assigned).isoformat(),
        "ack_deadline_utc": (assigned + timedelta(hours=8)).isoformat(),
        "resolution_sla_deadline_utc": res_deadline.isoformat(),
        "resolution_sla_stopped_at_utc": res_submitted.isoformat() if res_submitted else None,
        "ack_sla_met": True if acked else None,
        "resolution_sla_met": sla_met,
        "initial_ack_delay_hours": init_ack,
        "final_resolution_duration_hours": 24.0 if res_submitted else None,
        "total_lifecycle_hours": 72.0 if closed else None,
    }


def test_time_aware_splitter_enforces_chronological_70_15_15_and_rejects_invalid_or_tiny():
    base = datetime(2026, 1, 1, 0, 0, 0, tzinfo=timezone.utc)
    rows = [_make_row(i, created_at=base + timedelta(hours=i)) for i in reversed(range(100))]
    # Two invalid rows that must be excluded: 100 valid remain -> train=70, val=15, test=15
    rows.append({"created_at_utc": None, "public_complaint_id": "GD-INV-01"})
    rows.append({"created_at_utc": "invalid-date-format", "public_complaint_id": "GD-INV-02"})

    df = pd.DataFrame(rows)
    splitter = TimeAwareSplitter()
    train_df, val_df, test_df = splitter.split(df)

    assert len(train_df) == 70
    assert len(val_df) == 15
    assert len(test_df) == 15

    train_times = pd.to_datetime(train_df["created_at_utc"], utc=True)
    val_times = pd.to_datetime(val_df["created_at_utc"], utc=True)
    test_times = pd.to_datetime(test_df["created_at_utc"], utc=True)

    assert train_times.is_monotonic_increasing
    assert val_times.is_monotonic_increasing
    assert test_times.is_monotonic_increasing
    assert train_times.max() < val_times.min()
    assert val_times.max() < test_times.min()

    with pytest.raises(ValueError, match="empty"):
        splitter.split(pd.DataFrame(columns=df.columns))

    with pytest.raises(ValueError, match="too small"):
        splitter.split(df.head(5))


def test_time_aware_splitter_mixed_timezone_offsets_sorted_in_utc():
    # 2026-10-01T02:00:00+05:00 == 2026-09-30T21:00:00Z in UTC!
    # Must sort BEFORE 2026-09-30T22:00:00Z and 2026-10-01T00:00:00Z!
    base_utc = datetime(2026, 9, 30, 10, 0, 0, tzinfo=timezone.utc)
    rows = [_make_row(i, created_at=base_utc + timedelta(minutes=i * 10)) for i in range(17)]
    rows.append(_make_row(50, created_at="2026-09-30T22:00:00Z"))
    rows.append(_make_row(51, created_at="2026-10-01T02:00:00+05:00"))  # 21:00 UTC
    rows.append(_make_row(52, created_at="2026-10-01T00:00:00Z"))

    df = pd.DataFrame(rows)
    splitter = TimeAwareSplitter()
    train_df, val_df, test_df = splitter.split(df)

    combined = pd.concat([train_df, val_df, test_df], ignore_index=True)
    combined_ids = combined["public_complaint_id"].tolist()
    assert combined_ids.index("GD-20260101-0051") < combined_ids.index("GD-20260101-0050")
    assert combined_ids.index("GD-20260101-0050") < combined_ids.index("GD-20260101-0052")


def test_time_split_config_rejects_invalid_ratio_sum():
    with pytest.raises(ValueError, match="sum to 1.0"):
        TimeSplitConfig(train_ratio=0.70, val_ratio=0.20, test_ratio=0.20)


def test_feature_transformer_reproducibility_missing_values_and_unseen_categories():
    base = datetime(2026, 1, 1, 8, 0, 0, tzinfo=timezone.utc)
    train_rows = [
        _make_row(
            i,
            created_at=base + timedelta(days=i),
            priority=None if i % 5 == 0 else 2.0,
            ack_hours=None if i % 4 == 0 else 3.0,
            transfer_count=0,
        )
        for i in range(40)
    ]
    test_rows = [
        _make_row(
            999,
            created_at=base + timedelta(days=50),
            dept_id="syn_dept_unseen",
            cat_id="syn_cat_999",
            area="Unseen Locality",
            priority=None,
            ack_hours=None,
            transfer_count=0,
        )
    ]
    train_df = pd.DataFrame(train_rows)
    test_df = pd.DataFrame(test_rows)

    t1 = FeatureTransformer(expected_is_synthetic=True)
    X_train1, meta1 = t1.fit_transform(train_df)
    X_test1, meta_test = t1.transform(test_df)

    t2 = FeatureTransformer(expected_is_synthetic=True)
    X_train2, _ = t2.fit_transform(train_df)

    assert np.array_equal(X_train1, X_train2)
    assert not np.isnan(X_train1).any()
    assert not np.isnan(X_test1).any()
    assert X_test1.shape == (1, X_train1.shape[1])
    assert meta1.is_synthetic is True
    assert meta_test.sample_count == 1
    assert set(meta1.raw_input_columns) == set(CATEGORICAL_INPUT_FEATURES) | set(NUMERIC_INPUT_FEATURES)


def test_active_complaint_inference_with_explicit_prediction_time_utc():
    base = datetime(2026, 1, 1, 10, 0, 0, tzinfo=timezone.utc)
    train_df = pd.DataFrame(
        [_make_row(i, created_at=base + timedelta(days=i), transfer_count=0) for i in range(25)]
    )

    transformer = FeatureTransformer(expected_is_synthetic=True)
    transformer.fit(train_df)

    active_created = datetime(2026, 3, 1, 0, 0, 0, tzinfo=timezone.utc)
    prediction_cutoff = datetime(2026, 3, 1, 10, 0, 0, tzinfo=timezone.utc)
    active_row = _make_row(
        801,
        created_at=active_created,
        breached=None,
        ack_hours=None,
        initial_ack_delay_hours=None,
        transfer_count=0,
        reopen_count=0,
    )
    active_df = pd.DataFrame([active_row])

    raw_active = transformer._build_raw_feature_frame(active_df, prediction_time_utc=prediction_cutoff)
    assert raw_active.loc[0, "age_at_prediction_hours"] == 10.0
    assert raw_active.loc[0, "time_remaining_to_sla_hours"] == 111.0
    assert pd.isna(raw_active.loc[0, "initial_ack_delay_hours"])

    X_active, meta_active = transformer.transform(active_df, prediction_time_utc=prediction_cutoff)
    assert X_active.shape == (1, len(meta_active.encoded_feature_names))
    assert not np.isnan(X_active).any()


def test_h2_multi_hop_transfer_preserves_initial_ack_delay_and_blocks_reopen_leakage():
    base = datetime(2026, 1, 1, 10, 0, 0, tzinfo=timezone.utc)

    # Row 1: Transferred complaint (transfer_count=2) with reconstructed initial_ack=1.5h -> preserved!
    transferred_preserved = _make_row(
        1,
        created_at=base,
        ack_hours=20.0,
        initial_ack_delay_hours=1.5,
        transfer_count=2,
        reopen_count=0,
    )
    # Row 2: Transferred complaint missing initial_ack -> must NOT fall back to later transfer ack!
    transferred_missing = _make_row(
        2,
        created_at=base + timedelta(days=1),
        ack_hours=20.0,
        initial_ack_delay_hours=None,
        transfer_count=1,
        reopen_count=0,
    )
    # Row 3: Normal complaint (transfer=0, reopen=0) -> valid fallback to ack_hours (3.0h)
    normal_fallback = _make_row(
        3,
        created_at=base + timedelta(days=2),
        ack_hours=3.0,
        initial_ack_delay_hours=None,
        transfer_count=0,
        reopen_count=0,
    )

    df = pd.DataFrame([transferred_preserved, transferred_missing, normal_fallback])
    transformer = FeatureTransformer(expected_is_synthetic=True)
    raw = transformer._build_raw_feature_frame(df)

    assert "reopen_count" not in raw.columns
    assert raw.loc[0, "initial_ack_delay_hours"] == 1.5
    assert pd.isna(raw.loc[1, "initial_ack_delay_hours"])
    assert raw.loc[2, "initial_ack_delay_hours"] == 3.0

    # Verify mutating post-prediction reopen_count / reopened_at does not change transformed features
    df_reopened = df.copy()
    df_reopened["reopen_count"] = [1, 2, 3]
    df_reopened["reopened_at_utc"] = (base + timedelta(days=10)).isoformat()
    X1, _ = transformer.fit_transform(df)
    X2, _ = transformer.transform(df_reopened)
    assert np.allclose(X1, X2)


def test_determine_delay_labels_derives_from_timestamps_when_sla_met_is_null():
    base = datetime(2026, 4, 1, 0, 0, 0, tzinfo=timezone.utc)
    r_ontime = _make_row(1, created_at=base, breached=None)
    r_ontime["resolution_sla_met"] = None
    r_ontime["resolution_sla_deadline_utc"] = (base + timedelta(hours=48)).isoformat()
    r_ontime["resolution_sla_stopped_at_utc"] = (base + timedelta(hours=36)).isoformat()

    r_breached = _make_row(2, created_at=base, breached=None)
    r_breached["resolution_sla_met"] = None
    r_breached["resolution_sla_deadline_utc"] = (base + timedelta(hours=48)).isoformat()
    r_breached["resolution_sla_stopped_at_utc"] = None
    r_breached["resolution_submitted_at_utc"] = (base + timedelta(hours=60)).isoformat()

    r_unknown = _make_row(3, created_at=base, breached=None)
    r_unknown["resolution_sla_met"] = None
    r_unknown["resolution_sla_deadline_utc"] = None
    r_unknown["resolution_sla_stopped_at_utc"] = None
    r_unknown["resolution_submitted_at_utc"] = None

    labels = determine_delay_labels(pd.DataFrame([r_ontime, r_breached, r_unknown]))
    assert labels.iloc[0] == 0.0
    assert labels.iloc[1] == 1.0
    assert pd.isna(labels.iloc[2])


def test_leakage_prevention_blocks_post_prediction_fields_and_outcome_mutations():
    for col in (
        "closed_at_utc",
        "resolution_submitted_at_utc",
        "final_resolution_duration_hours",
        "status",
        "citizen_rating",
        "reopen_count",
        "reopened_at_utc",
        "title",
        "citizen_email",
    ):
        with pytest.raises(LeakageViolationError):
            validate_no_leakage_or_pii([col])

    base = datetime(2026, 1, 1, 10, 0, 0, tzinfo=timezone.utc)
    df_a = pd.DataFrame(
        [_make_row(i, created_at=base + timedelta(days=i), breached=(i % 2 == 0)) for i in range(20)]
    )
    df_b = df_a.copy()

    df_b["status"] = 11
    df_b["citizen_rating"] = 1
    df_b["has_citizen_feedback"] = False
    df_b["reopen_count"] = 2
    df_b["final_resolution_duration_hours"] = 999.0
    df_b["closed_at_utc"] = (base + timedelta(days=90)).isoformat()
    df_b["resolution_submitted_at_utc"] = (base + timedelta(days=80)).isoformat()
    df_b["resolution_sla_met"] = False

    transformer = FeatureTransformer(expected_is_synthetic=True)
    X_a, meta = transformer.fit_transform(df_a)
    X_b, _ = transformer.transform(df_b)

    assert np.allclose(X_a, X_b)
    assert set(meta.encoded_feature_names).isdisjoint(PROHIBITED_LEAKAGE_COLUMNS)


def test_data_readiness_gates_enforced_accurately():
    base = datetime(2026, 1, 1, 0, 0, 0, tzinfo=timezone.utc)
    checker = DataReadinessChecker()

    small_rows = [
        _make_row(
            i,
            created_at=base + timedelta(days=i),
            breached=(i < 4),
            area="Gulberg III" if i < 6 else f"Sparse_{i}",
        )
        for i in range(25)
    ]
    rep_small = checker.evaluate(pd.DataFrame(small_rows), expected_is_synthetic=True)
    assert rep_small.delay_gate.is_ready is False
    assert rep_small.demand_gate.is_ready is False
    assert rep_small.demand_gate.recommended_mode == "moving_average_baseline"
    assert rep_small.performance_gate.is_ready_for_ml is False
    assert rep_small.performance_gate.recommended_mode == "statistical_baseline"
    assert rep_small.hotspot_gate.eligible_buckets == 1
    assert rep_small.hotspot_gate.suppressed_buckets > 0

    good_rows = [
        _make_row(i, created_at=base + timedelta(days=i % 35), breached=(i < 15))
        for i in range(60)
    ]
    rep_good = checker.evaluate(pd.DataFrame(good_rows), expected_is_synthetic=True)
    assert rep_good.delay_gate.is_ready is True
    assert rep_good.delay_gate.breach_count == 15
    assert rep_good.delay_gate.on_time_count == 45
    assert rep_good.demand_gate.is_ready is True
    assert rep_good.demand_gate.recommended_mode == "ml_and_baseline"
    assert rep_good.performance_gate.is_ready_for_ml is False


def test_hotspot_sparse_suppression_and_contiguous_calendar_day_zero_filled_demand_lags():
    rows = [
        _make_row(1, created_at=datetime(2026, 2, 1, 10, 0, tzinfo=timezone.utc), area="Gulberg III", cat_id="syn_cat_01"),
        _make_row(2, created_at=datetime(2026, 2, 1, 15, 0, tzinfo=timezone.utc), area="Gulberg III", cat_id="syn_cat_01"),
        _make_row(3, created_at=datetime(2026, 2, 3, 12, 0, tzinfo=timezone.utc), area="Gulberg III", cat_id="syn_cat_01"),
        _make_row(4, created_at=datetime(2026, 2, 9, 12, 0, tzinfo=timezone.utc), area="Gulberg III", cat_id="syn_cat_01"),
        _make_row(5, created_at=datetime(2026, 2, 10, 12, 0, tzinfo=timezone.utc), area="Gulberg III", cat_id="syn_cat_01"),
    ]
    rows.extend(
        [
            _make_row(100 + i, created_at=datetime(2026, 2, 1 + i, 12, 0, tzinfo=timezone.utc), area="Sparse Town", cat_id="syn_cat_02")
            for i in range(3)
        ]
    )
    df = pd.DataFrame(rows)

    hotspot = FeatureTransformer.build_hotspot_frame(
        df, expected_is_synthetic=True, min_bucket_cases=5
    )
    gulberg_rows = hotspot[hotspot["approximate_area"] == "Gulberg III"]
    sparse_rows = hotspot[hotspot["approximate_area"] == "Sparse Town"]
    assert not bool(gulberg_rows["is_suppressed"].any())
    assert int(gulberg_rows["complaint_count"].sum()) == 5
    assert bool(sparse_rows["is_suppressed"].all())
    assert int(sparse_rows["complaint_count"].sum()) == 0

    demand = FeatureTransformer.build_daily_demand_frame(df, expected_is_synthetic=True)
    cat1 = demand[demand["category_id"] == "syn_cat_01"].reset_index(drop=True)
    assert len(cat1) == 10
    assert pd.isna(cat1.loc[0, "lag_1d"])
    assert cat1.loc[1, "complaint_count"] == 0
    assert cat1.loc[1, "lag_1d"] == 2.0
    assert cat1.loc[2, "complaint_count"] == 1
    assert cat1.loc[2, "lag_1d"] == 0.0
    assert cat1.loc[2, "rolling_mean_7d"] == 1.0
    assert cat1.loc[9, "lag_7d"] == 1.0


def test_real_vs_synthetic_provenance_separation_and_empty_fit_guard():
    base = datetime(2026, 3, 1, 0, 0, 0, tzinfo=timezone.utc)
    mixed_df = pd.DataFrame(
        [
            _make_row(1, created_at=base, is_synthetic=True),
            _make_row(2, created_at=base + timedelta(hours=1), is_synthetic=False),
        ]
    )
    checker = DataReadinessChecker()
    with pytest.raises(ProvenanceViolationError):
        checker.evaluate(mixed_df, expected_is_synthetic=True)

    transformer = FeatureTransformer(expected_is_synthetic=True)
    with pytest.raises(ProvenanceViolationError):
        transformer.fit(mixed_df)

    with pytest.raises(FeaturePipelineError):
        transformer.fit(pd.DataFrame(columns=mixed_df.columns))


def test_synthetic_v2_curated_pipeline_integration():
    v2_path = get_settings().curated_data_path / "curated_synthetic_v2_complaints.parquet"
    if not v2_path.exists():
        pytest.skip("curated_synthetic_v2_complaints.parquet not generated in this environment.")

    df_v2 = pd.read_parquet(v2_path)
    readiness = DataReadinessChecker().evaluate(df_v2, expected_is_synthetic=True)
    assert readiness.delay_gate.is_ready is True
    assert readiness.demand_gate.is_ready is True
    assert readiness.hotspot_gate.is_ready is True

    splitter = TimeAwareSplitter()
    train_df, val_df, test_df = splitter.split(df_v2)
    assert len(train_df) + len(val_df) + len(test_df) == len(df_v2)

    transformer = FeatureTransformer(expected_is_synthetic=True)
    X_train, meta_train = transformer.fit_transform(train_df)
    X_val, _ = transformer.transform(val_df)
    X_test, _ = transformer.transform(test_df)

    assert X_train.shape[0] == len(train_df)
    assert X_val.shape[0] == len(val_df)
    assert X_test.shape[0] == len(test_df)
    assert X_train.shape[1] == X_val.shape[1] == X_test.shape[1]
    assert meta_train.is_synthetic is True

    y_train = determine_delay_labels(train_df)
    assert int(y_train.notna().sum()) >= 50
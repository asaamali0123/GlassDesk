import ast
import json
from datetime import datetime, timedelta, timezone
from pathlib import Path

import pandas as pd
import pytest
from pydantic import ValidationError

from app.data.synthetic_catalog import (
    CATEGORIES,
    CLOSED_OUTCOME_STATUSES,
    DEPARTMENTS,
    LAHORE_APPROXIMATE_AREAS,
    PROHIBITED_PII_KEYS,
    SLA_TARGETS_HOURS,
    ActionTypes,
    ComplaintStatus,
    UserRole,
)
from app.data.synthetic_generator import (
    export_synthetic_dataset,
    generate_synthetic_dataset,
)
from app.schemas.synthetic import (
    SCENARIO_NAMES,
    SyntheticDatasetBundle,
    SyntheticDatasetManifest,
    SyntheticGeneratorConfig,
)

IDS_ROOT = Path(__file__).resolve().parents[1]


def test_same_seed_produces_identical_records_and_files(tmp_path: Path):
    cfg1 = SyntheticGeneratorConfig(record_count=120, seed=20261207)
    cfg2 = SyntheticGeneratorConfig(record_count=120, seed=20261207)

    bundle1 = generate_synthetic_dataset(cfg1)
    bundle2 = generate_synthetic_dataset(cfg2)

    assert bundle1.model_dump(mode="json") == bundle2.model_dump(mode="json")

    dir1 = tmp_path / "run1"
    dir2 = tmp_path / "run2"
    paths1 = export_synthetic_dataset(bundle1, output_dir=dir1)
    paths2 = export_synthetic_dataset(bundle2, output_dir=dir2)

    assert paths1["json"].read_text(encoding="utf-8") == paths2["json"].read_text(encoding="utf-8")
    assert paths1["csv"].read_text(encoding="utf-8") == paths2["csv"].read_text(encoding="utf-8")
    assert paths1["manifest"].read_text(encoding="utf-8") == paths2["manifest"].read_text(encoding="utf-8")


def test_different_seeds_produce_different_generated_data():
    bundle_a = generate_synthetic_dataset(SyntheticGeneratorConfig(record_count=100, seed=101))
    bundle_b = generate_synthetic_dataset(SyntheticGeneratorConfig(record_count=100, seed=202))

    ids_a = [c.public_complaint_id for c in bundle_a.complaints]
    ids_b = [c.public_complaint_id for c in bundle_b.complaints]
    assert ids_a != ids_b

    ts_a = [c.created_at_utc for c in bundle_a.complaints]
    ts_b = [c.created_at_utc for c in bundle_b.complaints]
    assert ts_a != ts_b


def test_all_five_departments_represented_according_to_weights():
    bundle = generate_synthetic_dataset(SyntheticGeneratorConfig(record_count=1200, seed=20261207))

    cat_by_id = {c.id: c for c in CATEGORIES}
    initial_dept_counts = {d.code: 0 for d in DEPARTMENTS}
    for rec in bundle.complaints:
        initial_dept_counts[cat_by_id[rec.category_id].department_code] += 1

    assert initial_dept_counts == {
        "WS": 336,
        "MS": 312,
        "TR": 264,
        "PH": 168,
        "PE": 120,
    }
    assert len(bundle.departments) == 5
    assigned_depts = {c.assigned_department_name for c in bundle.complaints if c.assigned_department_name}
    assert assigned_depts == {d.name for d in DEPARTMENTS}


def test_exact_14_categories_and_mappings_respected():
    bundle = generate_synthetic_dataset(SyntheticGeneratorConfig(record_count=1200, seed=20261207))

    assert len(bundle.categories) == 14
    expected_map = {c.id: (c.name, c.department_id) for c in CATEGORIES}
    actual_map = {c.id: (c.name, c.default_department_id) for c in bundle.categories}
    assert actual_map == expected_map

    seen_category_ids = {rec.category_id for rec in bundle.complaints}
    assert seen_category_ids == set(expected_map.keys())
    for rec in bundle.complaints:
        assert rec.category_name == expected_map[rec.category_id][0]


def test_scenario_ratios_and_workflow_requirements():
    bundle = generate_synthetic_dataset(SyntheticGeneratorConfig(record_count=1200, seed=20261207))

    assert bundle.manifest.scenario_counts == {
        "baseline_resolved": 564,
        "monsoon_surge": 216,
        "multi_hop_transfer": 144,
        "disputed_rework": 120,
        "seven_day_auto_closure": 96,
        "open_in_flight": 60,
    }

    by_scenario: dict[str, list] = {name: [] for name in SCENARIO_NAMES}
    for rec in bundle.complaints:
        by_scenario[rec.scenario_name].append(rec)

    # Monsoon surge: Jul-Sep timestamps and Lahore areas
    for rec in by_scenario["monsoon_surge"]:
        assert rec.created_at_utc.month in (7, 8, 9)
        assert rec.approximate_area in LAHORE_APPROXIMATE_AREAS

    # Multi-hop transfers: 2-3 genuine transfers with acknowledgment after each transfer
    for rec in by_scenario["multi_hop_transfer"]:
        assert 2 <= rec.transfer_count <= 3
        transfer_events = [e for e in rec.events if e.action_type == ActionTypes.DEPARTMENT_TRANSFER]
        assert len(transfer_events) == rec.transfer_count
        for ev in transfer_events:
            assert ev.from_department_id != ev.to_department_id
            assert ev.to_status == int(ComplaintStatus.TRANSFERRED)

    # Disputed rework: dispute event + supervisor decision
    for rec in by_scenario["disputed_rework"]:
        assert rec.disputed_at_utc is not None
        assert rec.supervisor_decision_at_utc is not None
        assert rec.status in (
            int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
            int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD),
        )
        if rec.reopen_count > 0:
            assert rec.reopened_at_utc is not None
            assert rec.resolution_evidence_count >= 2

    # Seven-day auto-closure: ClosedNoCitizenResponse (11) after >= 7 days
    for rec in by_scenario["seven_day_auto_closure"]:
        assert rec.status == int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE)
        assert rec.resolution_submitted_at_utc is not None
        assert rec.review_deadline_utc == rec.resolution_submitted_at_utc + timedelta(days=7)
        assert rec.closed_at_utc is not None
        assert rec.closed_at_utc >= rec.review_deadline_utc
        auto_events = [e for e in rec.events if e.action_type == ActionTypes.AUTO_CLOSED_NO_RESPONSE]
        assert len(auto_events) == 1
        assert auto_events[0].actor_role == int(UserRole.ADMINISTRATOR)

    # Open in-flight: non-closed active/pending statuses
    for rec in by_scenario["open_in_flight"]:
        assert rec.status not in CLOSED_OUTCOME_STATUSES
        assert rec.closed_at_utc is None
        assert rec.has_citizen_feedback is False
        assert rec.citizen_rating is None

    # Feedback eligibility & ~45% missing ratio on closed complaints
    closed = [r for r in bundle.complaints if r.status in CLOSED_OUTCOME_STATUSES]
    missing = [r for r in closed if not r.has_citizen_feedback]
    assert len(closed) > 0
    assert abs((len(missing) / len(closed)) - 0.45) <= 0.02
    for r in bundle.complaints:
        if not r.has_citizen_feedback:
            assert r.citizen_rating is None
        else:
            assert r.status in CLOSED_OUTCOME_STATUSES
            assert 1 <= (r.citizen_rating or 0) <= 5


def test_lifecycle_timestamps_sla_calculations_and_as_of_cutoff():
    as_of = datetime(2026, 6, 1, 0, 0, 0, tzinfo=timezone.utc)
    cfg = SyntheticGeneratorConfig(record_count=300, seed=99, as_of_utc=as_of)
    bundle = generate_synthetic_dataset(cfg)

    for rec in bundle.complaints:
        assert cfg.start_utc <= rec.created_at_utc < min(cfg.end_utc, as_of)
        assert len(rec.events) >= 1
        assert rec.events[0].action_type == ActionTypes.SUBMISSION
        assert rec.events[0].timestamp_utc == rec.created_at_utc

        # Monotonic events and strict as_of_utc cap
        for i, ev in enumerate(rec.events):
            assert ev.timestamp_utc <= as_of
            if i > 0:
                assert ev.timestamp_utc >= rec.events[i - 1].timestamp_utc

        # SLA period math matches C# policy
        for p in rec.sla_periods:
            expected_ack_h, expected_res_h = SLA_TARGETS_HOURS[p.priority]
            expected_h = expected_ack_h if p.period_type == "Acknowledgment" else expected_res_h
            assert p.target_hours == expected_h
            assert p.deadline_utc == p.started_at_utc + timedelta(hours=expected_h)
            if p.completed_at_utc is not None:
                assert p.completed_at_utc <= as_of
                assert p.met_sla == (p.completed_at_utc <= p.deadline_utc)
            elif p.deadline_utc <= as_of:
                assert p.overdue_flagged_at_utc is not None
                assert p.overdue_flagged_at_utc <= as_of

        # Resolution evidence gate
        if rec.resolution_submitted_at_utc is not None:
            assert rec.resolution_evidence_count >= 1


def test_required_synthetic_metadata_present():
    bundle = generate_synthetic_dataset(
        SyntheticGeneratorConfig(
            record_count=50,
            seed=777,
            dataset_version="1.2.0",
            generator_version="1.1.0",
        )
    )
    assert bundle.manifest.is_synthetic is True
    assert bundle.manifest.dataset_version == "1.2.0"
    assert bundle.manifest.generator_version == "1.1.0"
    for rec in bundle.complaints:
        assert rec.is_synthetic is True
        assert rec.dataset_version == "1.2.0"
        assert rec.generator_version == "1.1.0"
        assert rec.scenario_name in SCENARIO_NAMES


def test_no_prohibited_pii_or_private_fields_generated():
    bundle = generate_synthetic_dataset(SyntheticGeneratorConfig(record_count=200, seed=555))
    dumped = bundle.model_dump(mode="json")

    def _collect_keys(node) -> set[str]:
        keys: set[str] = set()
        if isinstance(node, dict):
            for k, v in node.items():
                keys.add(k)
                keys.update(_collect_keys(v))
        elif isinstance(node, list):
            for item in node:
                keys.update(_collect_keys(item))
        return keys

    found_keys = _collect_keys(dumped)
    assert found_keys.isdisjoint(PROHIBITED_PII_KEYS)

    for rec in bundle.complaints:
        assert rec.approximate_area in LAHORE_APPROXIMATE_AREAS
        assert "@" not in rec.approximate_area
        assert "@" not in rec.public_complaint_id


def test_invalid_configurations_are_rejected():
    with pytest.raises(ValidationError):
        SyntheticGeneratorConfig(record_count=-1)

    with pytest.raises(ValidationError):
        SyntheticGeneratorConfig(record_count=50001)

    with pytest.raises(ValidationError):
        SyntheticGeneratorConfig(
            start_utc=datetime(2026, 5, 1, tzinfo=timezone.utc),
            end_utc=datetime(2026, 4, 1, tzinfo=timezone.utc),
        )

    with pytest.raises(ValidationError):
        SyntheticGeneratorConfig(
            start_utc=datetime(2026, 1, 1, tzinfo=timezone.utc),
            as_of_utc=datetime(2025, 12, 1, tzinfo=timezone.utc),
        )

    with pytest.raises(ValidationError):
        SyntheticGeneratorConfig(
            scenario_ratios={
                "baseline_resolved": 0.50,
                "monsoon_surge": 0.18,
                "multi_hop_transfer": 0.12,
                "disputed_rework": 0.10,
                "seven_day_auto_closure": 0.08,
                "open_in_flight": 0.05,  # sum != 1.0
            }
        )

    with pytest.raises(ValidationError):
        SyntheticGeneratorConfig(
            department_weights={"WS": 0.5, "MS": 0.5, "TR": 0.0, "PH": 0.0, "PE": 0.0}
        )

    with pytest.raises(ValidationError):
        SyntheticGeneratorConfig(missing_feedback_ratio=1.2)


def test_output_files_can_be_parsed_and_validated(tmp_path: Path):
    bundle = generate_synthetic_dataset(SyntheticGeneratorConfig(record_count=100, seed=20261207))
    paths = export_synthetic_dataset(bundle, output_dir=tmp_path)

    parsed_bundle = SyntheticDatasetBundle.model_validate_json(
        paths["json"].read_text(encoding="utf-8")
    )
    assert parsed_bundle.manifest.total_complaints == 100
    assert len(parsed_bundle.complaints) == 100

    parsed_manifest = SyntheticDatasetManifest.model_validate_json(
        paths["manifest"].read_text(encoding="utf-8")
    )
    assert parsed_manifest.is_synthetic is True
    assert parsed_manifest.output_files == [
        "synthetic_complaints.json",
        "synthetic_complaints.csv",
        "synthetic_manifest.json",
    ]

    df = pd.read_csv(paths["csv"])
    assert len(df) == 100
    assert bool(df["is_synthetic"].all()) is True
    assert set(df.columns).isdisjoint(PROHIBITED_PII_KEYS)


def test_empty_and_boundary_configurations(tmp_path: Path):
    empty_bundle = generate_synthetic_dataset(SyntheticGeneratorConfig(record_count=0, seed=42))
    assert empty_bundle.manifest.total_complaints == 0
    assert empty_bundle.complaints == []
    paths = export_synthetic_dataset(empty_bundle, output_dir=tmp_path)
    df_empty = pd.read_csv(paths["csv"])
    assert len(df_empty) == 0

    single_bundle = generate_synthetic_dataset(SyntheticGeneratorConfig(record_count=1, seed=42))
    assert single_bundle.manifest.total_complaints == 1
    assert len(single_bundle.complaints) == 1

    # as_of_utc == start_utc is invalid when record_count > 0
    start = datetime(2025, 7, 1, tzinfo=timezone.utc)
    with pytest.raises(ValueError):
        generate_synthetic_dataset(
            SyntheticGeneratorConfig(record_count=5, start_utc=start, as_of_utc=start)
        )


def test_generator_has_no_mongodb_or_external_network_dependencies():
    target_files = [
        IDS_ROOT / "app" / "schemas" / "synthetic.py",
        IDS_ROOT / "app" / "data" / "synthetic_catalog.py",
        IDS_ROOT / "app" / "data" / "synthetic_generator.py",
    ]
    forbidden_modules = {"pymongo", "motor", "mongoengine", "httpx", "httpx2", "requests", "urllib"}

    for path in target_files:
        tree = ast.parse(path.read_text(encoding="utf-8"))
        for node in ast.walk(tree):
            if isinstance(node, ast.Import):
                for alias in node.names:
                    assert alias.name.split(".")[0] not in forbidden_modules
            elif isinstance(node, ast.ImportFrom) and node.module:
                assert node.module.split(".")[0] not in forbidden_modules
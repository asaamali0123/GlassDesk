from dataclasses import dataclass
from enum import IntEnum

from app.schemas.extraction import (
    ActiveSlaPolicyExtract,
    CategoryExtract,
    DepartmentExtract,
)


class UserRole(IntEnum):
    CITIZEN = 1
    VERIFICATION_OFFICER = 2
    DEPARTMENT_OFFICER = 3
    SUPERVISOR = 4
    ADMINISTRATOR = 5


class PriorityLevel(IntEnum):
    LOW = 1
    NORMAL = 2
    HIGH = 3
    CRITICAL = 4


class UrgencyLevel(IntEnum):
    LOW = 1
    NORMAL = 2
    HIGH = 3


class ComplaintStatus(IntEnum):
    SUBMITTED = 1
    UNDER_VERIFICATION = 2
    AWAITING_CITIZEN_INFO = 3
    VERIFIED_ASSIGNED = 4
    ACKNOWLEDGMENT_PENDING = 5
    IN_PROGRESS = 6
    TRANSFERRED = 7
    AWAITING_CITIZEN_REVIEW = 8
    DISPUTED = 9
    RESOLVED_CITIZEN_CONFIRMED = 10
    CLOSED_NO_CITIZEN_RESPONSE = 11
    REOPENING_REQUESTED = 12
    REOPENED = 13
    CANCELLED_OR_REJECTED = 14
    RESOLVED_SUPERVISOR_UPHELD = 15


CLOSED_OUTCOME_STATUSES: tuple[int, ...] = (
    int(ComplaintStatus.RESOLVED_CITIZEN_CONFIRMED),
    int(ComplaintStatus.CLOSED_NO_CITIZEN_RESPONSE),
    int(ComplaintStatus.RESOLVED_SUPERVISOR_UPHELD),
)


class ActionTypes:
    SUBMISSION = "Submission"
    VERIFICATION_AND_ROUTING = "Verification & Routing"
    DEPARTMENT_ACKNOWLEDGMENT = "Department Acknowledgment"
    PROGRESS_UPDATE = "Progress Update"
    DEPARTMENT_TRANSFER = "Department Transfer"
    RESOLUTION_SUBMITTED = "Resolution Submitted"
    RESOLUTION_ACCEPTED = "Resolution Accepted"
    RESOLUTION_DISPUTED = "Resolution Disputed"
    AUTO_CLOSED_NO_RESPONSE = "Auto-Closed (No Citizen Response)"
    DISPUTE_APPROVED_REOPEN = "Dispute Approved (Reopened for Rework)"
    DISPUTE_REJECTED_UPHELD = "Dispute Rejected (Resolution Upheld)"
    REOPENING_REQUESTED = "Reopening Requested"
    REOPENING_APPROVED = "Reopening Approved"
    REOPENING_REJECTED = "Reopening Rejected"
    CITIZEN_FEEDBACK_SUBMITTED = "Citizen Feedback Submitted"


@dataclass(frozen=True)
class DepartmentDef:
    id: str
    code: str
    name: str


@dataclass(frozen=True)
class CategoryDef:
    id: str
    name: str
    department_code: str
    department_id: str
    department_name: str


# Exact 5 approved departments matching C# DatabaseSeeder.cs
DEPARTMENTS: tuple[DepartmentDef, ...] = (
    DepartmentDef(id="syn_dept_ms", code="MS", name="Municipal Services"),
    DepartmentDef(id="syn_dept_ws", code="WS", name="Water and Sanitation"),
    DepartmentDef(id="syn_dept_ph", code="PH", name="Public Health-Service Administration"),
    DepartmentDef(id="syn_dept_pe", code="PE", name="Public Education-Service Administration"),
    DepartmentDef(id="syn_dept_tr", code="TR", name="Transport and Road Services"),
)

DEPT_BY_CODE: dict[str, DepartmentDef] = {d.code: d for d in DEPARTMENTS}
DEPT_BY_ID: dict[str, DepartmentDef] = {d.id: d for d in DEPARTMENTS}

# Exact 14 predefined categories and department mappings matching C# DatabaseSeeder.cs
_RAW_CATEGORIES: tuple[tuple[str, str, str], ...] = (
    ("syn_cat_01", "Street Cleaning & Debris", "MS"),
    ("syn_cat_02", "Illegal Waste Dumping", "MS"),
    ("syn_cat_03", "Public Park Maintenance", "MS"),
    ("syn_cat_04", "Broken Water Pipe / Leak", "WS"),
    ("syn_cat_05", "Sewage Overflow", "WS"),
    ("syn_cat_06", "Contaminated Water Supply", "WS"),
    ("syn_cat_07", "Clinic Hygiene Concern", "PH"),
    ("syn_cat_08", "Pest / Disease Vector Outbreak", "PH"),
    ("syn_cat_09", "Improper Medical Waste", "PH"),
    ("syn_cat_10", "School Facility Damage", "PE"),
    ("syn_cat_11", "Unsafe School Surroundings", "PE"),
    ("syn_cat_12", "Pothole / Road Surface Damage", "TR"),
    ("syn_cat_13", "Traffic Signal Malfunction", "TR"),
    ("syn_cat_14", "Missing or Damaged Signage", "TR"),
)

CATEGORIES: tuple[CategoryDef, ...] = tuple(
    CategoryDef(
        id=cat_id,
        name=cat_name,
        department_code=dept_code,
        department_id=DEPT_BY_CODE[dept_code].id,
        department_name=DEPT_BY_CODE[dept_code].name,
    )
    for cat_id, cat_name, dept_code in _RAW_CATEGORIES
)

CATEGORIES_BY_DEPT_CODE: dict[str, tuple[CategoryDef, ...]] = {
    code: tuple(c for c in CATEGORIES if c.department_code == code)
    for code in DEPT_BY_CODE
}

# Exact C# SlaSettings defaults (Version 1)
ACTIVE_SLA_POLICY = ActiveSlaPolicyExtract(
    version=1,
    critical_ack_hours=2,
    critical_resolution_hours=24,
    high_ack_hours=4,
    high_resolution_hours=48,
    normal_ack_hours=8,
    normal_resolution_hours=120,
    low_ack_hours=24,
    low_resolution_hours=240,
)

# PriorityLevel -> (AckHours, ResolutionHours)
SLA_TARGETS_HOURS: dict[int, tuple[int, int]] = {
    int(PriorityLevel.CRITICAL): (2, 24),
    int(PriorityLevel.HIGH): (4, 48),
    int(PriorityLevel.NORMAL): (8, 120),
    int(PriorityLevel.LOW): (24, 240),
}

# Approved 12 Pakistani municipal approximate localities (Lahore; zero street/PII)
LAHORE_APPROXIMATE_AREAS: tuple[str, ...] = (
    "Gulberg III",
    "Model Town",
    "Johar Town",
    "Iqbal Town",
    "Samanabad",
    "Wapda Town",
    "Garden Town",
    "Shadman",
    "Cantt Area",
    "DHA Phase 5",
    "Township",
    "Shahdara",
)

# Low-lying / drainage-sensitive localities weighted higher during Monsoon surge
MONSOON_AREA_WEIGHTS: tuple[float, ...] = (
    0.06,  # Gulberg III
    0.07,  # Model Town
    0.10,  # Johar Town
    0.12,  # Iqbal Town
    0.13,  # Samanabad
    0.07,  # Wapda Town
    0.06,  # Garden Town
    0.10,  # Shadman
    0.05,  # Cantt Area
    0.04,  # DHA Phase 5
    0.09,  # Township
    0.11,  # Shahdara
)

PUBLIC_ID_ALPHABET: str = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ"

# Prohibited PII, free-text, secret, and coordinate keys (both snake_case & camelCase)
PROHIBITED_PII_KEYS: frozenset[str] = frozenset(
    {
        "title",
        "description",
        "citizen_id",
        "citizenId",
        "citizen_full_name",
        "citizenFullName",
        "citizen_email",
        "citizenEmail",
        "citizen_phone",
        "citizenPhone",
        "actor_id",
        "actorId",
        "actor_name",
        "actorName",
        "internal_notes",
        "internalNotes",
        "priority_reason",
        "priorityReason",
        "resolution_summary",
        "resolutionSummary",
        "closure_reason",
        "closureReason",
        "dispute_reason",
        "disputeReason",
        "supervisor_decision_reason",
        "supervisorDecisionReason",
        "supervisor_actor_id",
        "supervisorActorId",
        "supervisor_actor_name",
        "supervisorActorName",
        "reopen_reason",
        "reopenReason",
        "resolved_by_user_id",
        "resolvedByUserId",
        "resolved_by_name",
        "resolvedByName",
        "public_summary",
        "publicSummary",
        "reason",
        "comment",
        "original_file_name",
        "originalFileName",
        "stored_file_name",
        "storedFileName",
        "relative_storage_path",
        "relativeStoragePath",
        "caption",
        "password_hash",
        "passwordHash",
        "service_api_key",
        "serviceApiKey",
        "latitude",
        "longitude",
        "street_address",
        "streetAddress",
        "house_number",
        "houseNumber",
    }
)


def build_department_extracts() -> list[DepartmentExtract]:
    return [
        DepartmentExtract(id=d.id, name=d.name, code=d.code) for d in DEPARTMENTS
    ]


def build_category_extracts() -> list[CategoryExtract]:
    return [
        CategoryExtract(
            id=c.id,
            name=c.name,
            default_department_id=c.department_id,
        )
        for c in CATEGORIES
    ]
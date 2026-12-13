from __future__ import annotations

import logging
from typing import Any

import pandas as pd
from pydantic import BaseModel, ConfigDict, Field

logger = logging.getLogger(__name__)


class TimeSplitConfig(BaseModel):
    model_config = ConfigDict(frozen=True)

    train_ratio: float = Field(default=0.70, gt=0.0, lt=1.0)
    val_ratio: float = Field(default=0.15, gt=0.0, lt=1.0)
    test_ratio: float = Field(default=0.15, gt=0.0, lt=1.0)
    timestamp_column: str = "created_at_utc"

    def __init__(self, **data: Any) -> None:
        super().__init__(**data)
        total = self.train_ratio + self.val_ratio + self.test_ratio
        if abs(total - 1.0) > 1e-6:
            raise ValueError(f"Split ratios must sum to 1.0 (got {total}).")


class TimeAwareSplitter:
    """
    Splits curated complaint DataFrames chronologically (Train / Validation / Test)
    using parsed UTC timestamps and stable mergesort ordering.
    Strictly prevents random sampling, string-sort offset bugs, or empty splits.
    """

    def __init__(self, config: TimeSplitConfig | None = None) -> None:
        self.config = config or TimeSplitConfig()

    def split(
        self, df: pd.DataFrame
    ) -> tuple[pd.DataFrame, pd.DataFrame, pd.DataFrame]:
        """
        Parse timestamps as UTC, exclude invalid/NaT rows, sort deterministically
        with mergesort, and partition into non-empty train (70%), validation (15%),
        and test (15%) splits.
        """
        if df is None or len(df) == 0:
            raise ValueError(
                "Cannot split an empty DataFrame into non-empty train, validation, and test sets."
            )

        col = self.config.timestamp_column
        if col not in df.columns:
            raise KeyError(
                f"Timestamp column '{col}' not found in DataFrame for chronological split."
            )

        parsed_ts = pd.to_datetime(df[col], utc=True, format="mixed", errors="coerce")
        valid_mask = parsed_ts.notna()
        excluded_count = int((~valid_mask).sum())

        if excluded_count > 0:
            logger.warning(
                "TimeAwareSplitter excluded %d row(s) with invalid or NaT '%s' timestamps.",
                excluded_count,
                col,
            )

        valid_df = df.loc[valid_mask].copy()
        n = len(valid_df)
        if n == 0:
            raise ValueError(
                f"All {len(df)} row(s) had invalid or NaT '{col}' timestamps; cannot split."
            )

        train_idx = int(n * self.config.train_ratio)
        val_idx = train_idx + int(n * self.config.val_ratio)

        if train_idx <= 0 or val_idx <= train_idx or val_idx >= n:
            raise ValueError(
                f"Dataset too small ({n} valid row(s)) to produce non-empty train/validation/test "
                f"splits with ratios ({self.config.train_ratio}/{self.config.val_ratio}/{self.config.test_ratio})."
            )

        sort_key_col = "__parsed_sort_ts_utc"
        valid_df[sort_key_col] = parsed_ts.loc[valid_mask]

        if "public_complaint_id" in valid_df.columns:
            sorted_df = valid_df.sort_values(
                by=[sort_key_col, "public_complaint_id"],
                ascending=[True, True],
                kind="mergesort",
            )
        else:
            sorted_df = valid_df.sort_values(
                by=[sort_key_col],
                ascending=[True],
                kind="mergesort",
            )

        sorted_df = sorted_df.drop(columns=[sort_key_col]).reset_index(drop=True)

        train_df = sorted_df.iloc[:train_idx].copy()
        val_df = sorted_df.iloc[train_idx:val_idx].copy()
        test_df = sorted_df.iloc[val_idx:].copy()

        logger.info(
            "TimeAwareSplitter completed chronological split: valid=%d (excluded_invalid=%d), "
            "train=%d, val=%d, test=%d",
            n,
            excluded_count,
            len(train_df),
            len(val_df),
            len(test_df),
        )
        return train_df, val_df, test_df
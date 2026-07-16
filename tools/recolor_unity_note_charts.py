#!/usr/bin/env python3
"""Recolor existing Unity note charts without changing chart timing or note types."""

import argparse
import copy
import hashlib
import json
from pathlib import Path

from generate_unity_note_charts import (
    COLOR_PATTERN_VERSION,
    apply_complex_color_pattern,
)


COLOR_POLICY = (
    "note colors use deterministic difficulty-specific multi-motif patterns "
    "with varied lengths, phrase-gap reseeding, balance control, and "
    "anti-repeat constraints"
)


def non_color_signature(document):
    normalized = copy.deepcopy(document)
    normalized.pop("colorPatternPolicy", None)
    for chart in normalized.get("charts", []):
        for key in list(chart):
            if key.lower().startswith("color"):
                chart.pop(key, None)
        for note in chart.get("notes", []):
            note["kind"] = "Wheel" if "Wheel" in note.get("kind", "") else "Tap"
    payload = json.dumps(
        normalized,
        ensure_ascii=False,
        sort_keys=True,
        separators=(",", ":"),
    ).encode("utf-8")
    return hashlib.sha256(payload).hexdigest()


def recolor_document(document):
    before_signature = non_color_signature(document)
    changed_colors = 0
    document["colorPatternPolicy"] = COLOR_POLICY
    charts = document.get("charts", [])
    if {chart.get("difficulty") for chart in charts} != {"EASY", "NORMAL", "HARD"}:
        raise ValueError("Expected EASY, NORMAL, and HARD charts")

    for chart in charts:
        notes = chart.get("notes", [])
        old_kinds = [note.get("kind", "") for note in notes]
        stats = apply_complex_color_pattern(notes, chart["difficulty"])
        changed_colors += sum(
            old != note.get("kind", "")
            for old, note in zip(old_kinds, notes)
        )
        chart["colorRunLength"] = stats["maximumRun"]
        chart["colorPattern"] = "multi_motif_anti_repeat"
        chart["colorPatternVersion"] = COLOR_PATTERN_VERSION
        chart["colorPatternSeed"] = stats["seed"]
        chart["colorPatternBankSize"] = stats["bankSize"]
        chart["colorUniqueEightPatternCount"] = stats[
            "uniqueEightPatternCount"
        ]
        chart["colorRepeatedFourBlockCount"] = stats[
            "repeatedFourBlockCount"
        ]
        chart["colorSwitchPercent"] = stats["switchPercent"]

    if non_color_signature(document) != before_signature:
        raise ValueError("A non-color chart field changed during recoloring")
    return changed_colors


def main():
    parser = argparse.ArgumentParser()
    default_project = (
        Path(__file__).resolve().parents[1]
        / "gmaejam2026"
        / "My project (1)"
    )
    parser.add_argument("--project", type=Path, default=default_project)
    args = parser.parse_args()

    chart_dir = args.project.resolve() / "Assets" / "Resources" / "NoteCharts"
    paths = sorted(chart_dir.glob("*.json"))
    if len(paths) != 112:
        raise ValueError(f"Expected 112 charts, found {len(paths)}")

    total_changed = 0
    for path in paths:
        document = json.loads(path.read_text(encoding="utf-8"))
        changed = recolor_document(document)
        total_changed += changed
        temporary = path.with_suffix(path.suffix + ".tmp")
        temporary.write_text(
            json.dumps(document, ensure_ascii=False, indent=2) + "\n",
            encoding="utf-8",
        )
        temporary.replace(path)
        print(f"{path.stem}: recolored {changed} notes", flush=True)

    print(
        f"Recolored {total_changed} note colors across {len(paths)} songs; "
        "timing, count, lane, and tap/wheel types are unchanged.",
        flush=True,
    )


if __name__ == "__main__":
    main()

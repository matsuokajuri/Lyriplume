#!/usr/bin/env python3
"""Align a desktop recording with AMDL diagnostics and verify rendered lyric handoffs."""

from __future__ import annotations

import argparse
import json
import math
import os
import statistics
import subprocess
import unicodedata
from bisect import bisect_left
from datetime import datetime, timedelta, timezone
from pathlib import Path


PALETTE = {
    0: (255, 0, 0),
    1: (0, 255, 0),
    2: (0, 0, 255),
    3: (0, 255, 255),
    4: (255, 0, 255),
    5: (255, 255, 0),
    6: (255, 255, 255),
    7: (255, 165, 0),
}
SAMPLE_OFFSETS = (-0.35, -0.20, -0.10, 0.0, 0.10, 0.20, 0.30, 0.40, 0.55, 0.70)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser()
    parser.add_argument("--video", required=True)
    parser.add_argument("--log", required=True)
    parser.add_argument("--manifest", required=True)
    parser.add_argument("--output-dir", required=True)
    parser.add_argument("--threshold-ms", type=float, default=180.0)
    return parser.parse_args()


def parse_time(value: str) -> datetime:
    return datetime.fromisoformat(value.replace("Z", "+00:00")).astimezone(timezone.utc)


def load_events(path: Path) -> list[dict]:
    events = []
    with path.open("r", encoding="utf-8-sig") as stream:
        for line in stream:
            if line.strip():
                item = json.loads(line)
                item["time"] = parse_time(item["timestampUtc"])
                events.append(item)
    return events


def run(command: list[str], *, capture: bool = False) -> subprocess.CompletedProcess:
    return subprocess.run(
        command,
        check=True,
        text=capture,
        capture_output=capture,
        encoding="utf-8" if capture else None,
    )


def extract_marker_phases(
    video: Path,
    marker: dict,
    frame_rate: int,
    output_dir: Path,
) -> list[int]:
    x = round(marker["left"])
    y = round(marker["top"])
    width = max(1, round(marker["right"] - marker["left"]))
    height = max(1, round(marker["bottom"] - marker["top"]))
    width -= width % 2
    height -= height % 2
    raw_path = output_dir / "marker.rgb"
    run([
        "ffmpeg", "-hide_banner", "-loglevel", "error", "-i", str(video),
        "-vf", f"fps={frame_rate},crop={width}:{height}:{x}:{y},format=rgb24",
        "-f", "rawvideo", "-y", str(raw_path),
    ])
    frame_bytes = width * height * 3
    raw = raw_path.read_bytes()
    phases = []
    for start in range(0, len(raw) - frame_bytes + 1, frame_bytes):
        frame = raw[start:start + frame_bytes]
        count = width * height
        rgb = tuple(sum(frame[channel::3]) / count for channel in range(3))
        phase = min(
            PALETTE,
            key=lambda candidate: sum(
                (rgb[index] - PALETTE[candidate][index]) ** 2 for index in range(3)
            ),
        )
        phases.append(phase)
    if not phases:
        raise RuntimeError("No marker frames were extracted from the recording")
    return phases


def phase_runs(phases: list[int], frame_rate: int) -> list[tuple[float, int]]:
    runs: list[tuple[int, int, int]] = []
    start = 0
    for index in range(1, len(phases) + 1):
        if index == len(phases) or phases[index] != phases[start]:
            runs.append((start, index - start, phases[start]))
            start = index
    stable = [run for run in runs if run[1] >= 2]
    return [(start / frame_rate, phase) for start, _, phase in stable]


def align_video_start(
    runs: list[tuple[float, int]],
    sync_events: list[dict],
    approximate_start: datetime,
) -> tuple[datetime, float]:
    candidates: list[tuple[float, datetime]] = []
    for video_time, phase in runs[:20]:
        for event in sync_events:
            if event["data"]["phase"] != phase:
                continue
            candidate = event["time"] - timedelta(seconds=video_time)
            if abs((candidate - approximate_start).total_seconds()) > 1:
                continue
            residuals = []
            for run_time, run_phase in runs:
                predicted = candidate + timedelta(seconds=run_time)
                matching = [
                    abs((item["time"] - predicted).total_seconds())
                    for item in sync_events
                    if item["data"]["phase"] == run_phase
                    and abs((item["time"] - predicted).total_seconds()) < 0.15
                ]
                if matching:
                    residuals.append(min(matching))
            if len(residuals) >= max(4, len(runs) // 3):
                candidates.append((statistics.median(residuals), candidate))
    if not candidates:
        raise RuntimeError("Unable to align video frames with ui.visual-sync events")
    error, start = min(candidates, key=lambda item: item[0])
    return start, error * 1000


def normalize(text: str) -> str:
    text = unicodedata.normalize("NFKC", text).replace("ー", "一")
    return "".join(character for character in text if character.isalnum())


def lcs_ratio(left: str, right: str) -> float:
    left = normalize(left)
    right = normalize(right)
    if not left or not right:
        return 0.0
    previous = [0] * (len(right) + 1)
    for left_character in left:
        current = [0]
        for index, right_character in enumerate(right, 1):
            current.append(
                previous[index - 1] + 1
                if left_character == right_character
                else max(previous[index], current[-1])
            )
        previous = current
    return previous[-1] / max(1, len(right))


def find_visual_text(
    visual_frames: list[dict],
    event_time: datetime,
    active_index: int,
    *,
    before: bool,
) -> str | None:
    candidates = [
        event for event in visual_frames
        if event["data"]["activeIndex"] == active_index
        and ((event["time"] <= event_time) if before else (event["time"] >= event_time))
        and abs((event["time"] - event_time).total_seconds()) <= 1
    ]
    if not candidates:
        return None
    selected = max(candidates, key=lambda event: event["time"]) if before else min(
        candidates, key=lambda event: event["time"]
    )
    return selected["data"].get("activeText")


def find_latest_visual_text(visual_frames: list[dict], event_time: datetime) -> str | None:
    candidates = [
        event for event in visual_frames
        if event["time"] <= event_time
        and event_time - event["time"] <= timedelta(seconds=1)
    ]
    if not candidates:
        return None
    return max(candidates, key=lambda event: event["time"])["data"].get("activeText")


def extract_sample_frames(
    video: Path,
    viewport: dict,
    frame_indices: list[int],
    output_dir: Path,
    frame_rate: int,
) -> list[Path]:
    frame_dir = output_dir / "ocr-frames"
    frame_dir.mkdir(parents=True, exist_ok=True)
    for existing in frame_dir.glob("*.png"):
        existing.unlink()
    x = round(viewport["left"])
    y = round(viewport["top"])
    width = max(1, round(viewport["right"] - viewport["left"]))
    height = max(1, round(viewport["bottom"] - viewport["top"]))
    for chunk_start in range(0, len(frame_indices), 40):
        chunk = frame_indices[chunk_start:chunk_start + 40]
        expression = "+".join(f"eq(n\\,{index})" for index in chunk)
        run([
            "ffmpeg", "-hide_banner", "-loglevel", "error", "-i", str(video),
            "-vf", f"fps={frame_rate},select={expression},crop={width}:{height}:{x}:{y}",
            "-fps_mode", "vfr", "-start_number", str(chunk_start + 1),
            "-y", str(frame_dir / "sample-%06d.png"),
        ])
    files = sorted(frame_dir.glob("sample-*.png"))
    if len(files) != len(frame_indices):
        raise RuntimeError(
            f"Expected {len(frame_indices)} OCR frames, extracted {len(files)}"
        )
    return files


def run_ocr(repo_root: Path, frame_dir: Path) -> list[dict]:
    project = repo_root / "tools" / "AppleMusicDesktopLyrics.VisualVerifier" / "AppleMusicDesktopLyrics.VisualVerifier.csproj"
    run(["dotnet", "build", str(project), "-c", "Release", "--nologo"])
    executable = project.parent / "bin" / "Release" / "net10.0-windows10.0.19041.0" / "AppleMusicDesktopLyrics.VisualVerifier.exe"
    completed = run([str(executable), "batch", str(frame_dir)], capture=True)
    return [json.loads(line) for line in completed.stdout.splitlines() if line.strip()]


def line_metrics(line: dict, expected: str, previous: str | None) -> dict:
    heights = [word["bounds"]["Height"] for word in line["words"]]
    tops = [word["bounds"]["Y"] for word in line["words"]]
    return {
        "text": line["Text"],
        "expectedRatio": lcs_ratio(line["Text"], expected),
        "previousRatio": lcs_ratio(line["Text"], previous or ""),
        "height": statistics.median(heights) if heights else 0,
        "top": min(tops) if tops else math.inf,
    }


def classify_frame(ocr: dict, expected: str, previous: str | None) -> dict:
    metrics = [line_metrics(line, expected, previous) for line in ocr["lines"]]
    expected_lines = [item for item in metrics if item["expectedRatio"] >= 0.5]
    previous_lines = [item for item in metrics if item["previousRatio"] >= 0.5]
    expected_best = max(
        expected_lines,
        key=lambda item: (item["height"] - item["top"] * 0.04, item["expectedRatio"]),
        default=None,
    )
    previous_best = max(
        previous_lines,
        key=lambda item: (item["height"] - item["top"] * 0.04, item["previousRatio"]),
        default=None,
    )
    expected_score = (
        expected_best["height"] - expected_best["top"] * 0.04
        if expected_best else -math.inf
    )
    previous_score = (
        previous_best["height"] - previous_best["top"] * 0.04
        if previous_best else -math.inf
    )
    expected_dominant = bool(
        expected_best
        and expected_best["height"] >= 20
        and expected_score >= previous_score
    )
    return {
        "expectedDominant": expected_dominant,
        "expected": expected_best,
        "previous": previous_best,
        "recognizedText": ocr["Text"],
    }


def create_contact_sheet(
    video: Path,
    frame_indices: list[int],
    output_path: Path,
    frame_rate: int,
) -> None:
    selected = frame_indices[:16]
    if not selected:
        return
    expression = "+".join(f"eq(n\\,{index})" for index in selected)
    columns = 4
    rows = math.ceil(len(selected) / columns)
    run([
        "ffmpeg", "-hide_banner", "-loglevel", "error", "-i", str(video),
        "-vf", (
            f"fps={frame_rate},select={expression},scale=860:360:force_original_aspect_ratio=decrease,"
            f"pad=860:360:(ow-iw)/2:(oh-ih)/2,tile={columns}x{rows}:padding=3:margin=3"
        ),
        "-frames:v", "1", "-y", str(output_path),
    ])


def main() -> int:
    args = parse_args()
    video = Path(args.video).resolve()
    log_path = Path(args.log).resolve()
    manifest_path = Path(args.manifest).resolve()
    output_dir = Path(args.output_dir).resolve()
    output_dir.mkdir(parents=True, exist_ok=True)
    repo_root = Path(__file__).resolve().parent.parent

    manifest = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
    frame_rate = int(manifest["frameRate"])
    approximate_start = parse_time(manifest["startedUtc"])
    events = load_events(log_path)
    bounds_events = [event for event in events if event["eventName"] == "ui.visual-bounds"]
    if not bounds_events:
        raise RuntimeError("Diagnostics log does not contain ui.visual-bounds")
    bounds = min(bounds_events, key=lambda event: abs((event["time"] - approximate_start).total_seconds()))["data"]

    phases = extract_marker_phases(video, bounds["marker"], frame_rate, output_dir)
    runs = phase_runs(phases, frame_rate)
    sync_events = [
        event for event in events
        if event["eventName"] == "ui.visual-sync"
        and abs((event["time"] - approximate_start).total_seconds()) < manifest["durationSeconds"] + 5
    ]
    video_start, alignment_error_ms = align_video_start(runs, sync_events, approximate_start)
    video_end = video_start + timedelta(seconds=len(phases) / frame_rate)

    visual_frames = [event for event in events if event["eventName"] == "ui.visual-frame"]
    line_change_events = [
        event for event in events
        if event["eventName"] == "ui.line-change"
        and video_start <= event["time"] <= video_end
    ]
    selection_events = [event for event in events if event["eventName"] == "lyrics.selection"]
    changes = []
    for line_change_position, event in enumerate(line_change_events):
        data = event["data"]
        previous_index = data.get("previousIndex")
        instant_transition = (
            previous_index in (None, -2147483648)
            or not data.get("animate", False)
        )
        expected = find_visual_text(visual_frames, event["time"], data["index"], before=False)
        previous = (
            find_latest_visual_text(visual_frames, event["time"])
            if instant_transition
            else find_visual_text(
                visual_frames, event["time"], previous_index, before=True
            )
        )
        if not expected:
            continue
        normalized_expected = normalize(expected)
        if len(normalized_expected) < 2 or expected.startswith(("正在", "请先", "连接失败")):
            continue
        selection_supersedes = any(
            timedelta(0) <= selection["time"] - event["time"] <= timedelta(milliseconds=80)
            for selection in selection_events
        )
        if selection_supersedes and not instant_transition:
            continue
        # The overlay no longer starts transitions ahead of the timestamp; the
        # app records whether a change was an ordinary animated handoff.
        natural_transition = not instant_transition and bool(data.get("animate"))
        if not natural_transition and line_change_position + 1 < len(line_change_events):
            next_change = line_change_events[line_change_position + 1]
            if next_change["time"] - event["time"] <= timedelta(milliseconds=450):
                continue
        transition_kind = (
            "selection"
            if instant_transition
            else "natural"
            if natural_transition
            else "discontinuity"
        )
        target_time = event["time"] + timedelta(milliseconds=(
            100 if instant_transition else lead_ms if natural_transition else 200
        ))
        target_video_seconds = (target_time - video_start).total_seconds()
        if not (0.5 <= target_video_seconds <= len(phases) / frame_rate - 0.8):
            continue
        changes.append({
            "event": event,
            "index": data["index"],
            "expected": expected,
            "previous": previous,
            "kind": transition_kind,
            "validUntil": (
                line_change_events[line_change_position + 1]["time"]
                if line_change_position + 1 < len(line_change_events)
                else video_end
            ),
            "targetTime": target_time,
            "targetVideoSeconds": target_video_seconds,
        })

    transition_events = sorted(
        line_change_events + selection_events,
        key=lambda event: event["time"],
    )
    for selection_position, selection in enumerate(selection_events):
        if not (video_start <= selection["time"] <= video_end):
            continue
        status = selection["data"].get("statusMessage")
        if not status or len(normalize(status)) < 2:
            continue
        next_selection = (
            selection_events[selection_position + 1]
            if selection_position + 1 < len(selection_events)
            else None
        )
        if next_selection and next_selection["time"] - selection["time"] <= timedelta(milliseconds=150):
            continue
        following = [
            event for event in transition_events if event["time"] > selection["time"]
        ]
        valid_until = following[0]["time"] if following else video_end
        target_time = selection["time"] + timedelta(milliseconds=100)
        if target_time >= valid_until:
            continue
        target_video_seconds = (target_time - video_start).total_seconds()
        if not (0 <= target_video_seconds <= len(phases) / frame_rate - 0.8):
            continue
        changes.append({
            "event": selection,
            "index": -1,
            "expected": status,
            "previous": find_latest_visual_text(visual_frames, selection["time"]),
            "kind": "message",
            "validUntil": valid_until,
            "targetTime": target_time,
            "targetVideoSeconds": target_video_seconds,
        })

    state_events = [
        event for event in events
        if event["eventName"] == "playback.anchor"
        and event["data"].get("decision") in (
            "state-change-preserve",  # pause
            "resume-local-clock",
            "resume-observe-audio-edge",
            "track-observe-stream-start",
        )
        and video_start <= event["time"] <= video_end
    ]
    state_boundaries = sorted(
        line_change_events + selection_events + state_events,
        key=lambda event: event["time"],
    )
    for state_event in state_events:
        expected = find_latest_visual_text(visual_frames, state_event["time"])
        if not expected or len(normalize(expected)) < 2:
            continue
        following = [
            event for event in state_boundaries if event["time"] > state_event["time"]
        ]
        valid_until = following[0]["time"] if following else video_end
        target_time = state_event["time"] + timedelta(milliseconds=50)
        if target_time >= valid_until:
            continue
        target_video_seconds = (target_time - video_start).total_seconds()
        if not (0 <= target_video_seconds <= len(phases) / frame_rate - 0.8):
            continue
        changes.append({
            "event": state_event,
            "index": -2,
            "expected": expected,
            "previous": expected,
            "kind": "state",
            "validUntil": valid_until,
            "targetTime": target_time,
            "targetVideoSeconds": target_video_seconds,
        })

    changes.sort(key=lambda change: change["targetTime"])

    frame_requests = []
    for change_index, change in enumerate(changes):
        for offset in SAMPLE_OFFSETS:
            sample_time = change["targetTime"] + timedelta(seconds=offset)
            if sample_time < change["event"]["time"]:
                continue
            if sample_time >= change["validUntil"] - timedelta(milliseconds=50):
                continue
            frame_index = round((change["targetVideoSeconds"] + offset) * frame_rate)
            frame_requests.append((frame_index, change_index, offset))
    unique_frames = sorted({request[0] for request in frame_requests if request[0] >= 0})
    if not unique_frames:
        report = {
            "video": str(video),
            "log": str(log_path),
            "videoStartUtc": video_start.isoformat(),
            "videoAlignmentMedianErrorMilliseconds": alignment_error_ms,
            "frameRate": frame_rate,
            "testedHandoffs": 0,
            "passedHandoffs": 0,
            "maximumAbsoluteVisualDeltaMilliseconds": None,
            "thresholdMilliseconds": args.threshold_ms,
            "passed": False,
            "status": "NO_OCR_HANDOFFS",
            "results": [],
        }
        (output_dir / "visual-report.json").write_text(
            json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8"
        )
        (output_dir / "visual-report.md").write_text(
            "# Visual lyric synchronization report\n\n"
            "No OCR-verifiable lyric handoff occurred during this recording.\n",
            encoding="utf-8",
        )
        print(json.dumps(report, ensure_ascii=False, indent=2))
        return 2
    extracted = extract_sample_frames(
        video, bounds["viewport"], unique_frames, output_dir, frame_rate
    )
    ocr_results = run_ocr(repo_root, extracted[0].parent)
    ocr_by_frame = dict(zip(unique_frames, ocr_results, strict=True))

    results = []
    for change_index, change in enumerate(changes):
        samples = []
        for frame_index, request_change_index, offset in frame_requests:
            if request_change_index != change_index or frame_index not in ocr_by_frame:
                continue
            classification = classify_frame(
                ocr_by_frame[frame_index], change["expected"], change["previous"]
            )
            samples.append({
                "frameIndex": frame_index,
                "offsetMilliseconds": offset * 1000,
                **classification,
            })
        samples.sort(key=lambda item: item["offsetMilliseconds"])
        first_dominant = next(
            (sample for sample in samples if sample["expectedDominant"]), None
        )
        delta_ms = first_dominant["offsetMilliseconds"] if first_dominant else None
        dominant_seen = False
        reverted = False
        for sample in samples:
            if sample["expectedDominant"]:
                dominant_seen = True
            elif dominant_seen:
                reverted = True
        allowed_delta_ms = (
            args.threshold_ms
            if change["kind"] == "natural"
            else max(args.threshold_ms, 250)
        )
        passed = bool(
            delta_ms is not None
            and abs(delta_ms) <= allowed_delta_ms
            and not reverted
        )
        results.append({
            "index": change["index"],
            "expected": change["expected"],
            "previous": change["previous"],
            "kind": change["kind"],
            "targetUtc": change["targetTime"].isoformat(),
            "targetVideoSeconds": change["targetVideoSeconds"],
            "visualHandoffDeltaMilliseconds": delta_ms,
            "allowedDeltaMilliseconds": allowed_delta_ms,
            "revertedAfterHandoff": reverted,
            "passed": passed,
            "samples": samples,
        })

    passed_count = sum(1 for result in results if result["passed"])
    deltas = [
        abs(result["visualHandoffDeltaMilliseconds"])
        for result in results
        if result["visualHandoffDeltaMilliseconds"] is not None
    ]
    report = {
        "video": str(video),
        "log": str(log_path),
        "videoStartUtc": video_start.isoformat(),
        "videoAlignmentMedianErrorMilliseconds": alignment_error_ms,
        "frameRate": frame_rate,
        "testedHandoffs": len(results),
        "passedHandoffs": passed_count,
        "maximumAbsoluteVisualDeltaMilliseconds": max(deltas, default=None),
        "thresholdMilliseconds": args.threshold_ms,
        "passed": bool(results) and passed_count == len(results),
        "results": results,
    }
    report_path = output_dir / "visual-report.json"
    report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")

    target_frames = [round(change["targetVideoSeconds"] * frame_rate) for change in changes]
    create_contact_sheet(video, target_frames, output_dir / "contact-sheet.png", frame_rate)

    summary_lines = [
        "# Visual lyric synchronization report",
        "",
        f"- Video/log alignment median error: {alignment_error_ms:.2f} ms",
        f"- Tested handoffs: {len(results)}",
        f"- Passed handoffs: {passed_count}",
        f"- Maximum absolute visual delta: {max(deltas, default=float('nan')):.1f} ms",
        f"- Threshold: {args.threshold_ms:.1f} ms",
        f"- Overall: {'PASS' if report['passed'] else 'FAIL'}",
        "",
        "| Target (s) | Kind | Visual delta (ms) | Reverted | Result | Lyric |",
        "|---:|---|---:|:---:|:---:|---|",
    ]
    for result in results:
        delta = result["visualHandoffDeltaMilliseconds"]
        summary_lines.append(
            f"| {result['targetVideoSeconds']:.3f} | "
            f"{result['kind']} | "
            f"{delta if delta is not None else 'missing'} | "
            f"{'yes' if result['revertedAfterHandoff'] else 'no'} | "
            f"{'PASS' if result['passed'] else 'FAIL'} | {result['expected']} |"
        )
    (output_dir / "visual-report.md").write_text(
        "\n".join(summary_lines) + "\n", encoding="utf-8"
    )
    print(json.dumps({key: value for key, value in report.items() if key != "results"}, ensure_ascii=False, indent=2))
    return 0 if report["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())

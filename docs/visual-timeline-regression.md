# Visual timeline regression

## What is verified

The visual test records the real Windows desktop at 3440x1440 and 30 fps while
Apple Music and the desktop lyric overlay are both visible. A diagnostic color
marker aligns encoded video frames with the application's monotonic event log.
Windows OCR then identifies the large lyric line in selected frames and compares
the moment it becomes visually dominant with the authoritative lyric timestamp.

The test deliberately distinguishes two transitions:

- Natural adjacent lyric changes keep the Apple Music-like spring and opacity
  animation. Their allowed visual error is 180 ms.
- Seeks, track changes, and other timeline discontinuities must display the
  target line directly instead of scrolling through unrelated retained lines.
  Their allowed settling time is 250 ms.

The generated recordings, OCR frames, contact sheets, JSON reports, and event
logs live under `artifacts/diagnostics/` and are intentionally ignored by Git.

## Failure found by recording

`visual-round-3` exposed a bug that did not appear in the timeline-only audit.
During rapid seeks, the previous line scrolled out of the clipped viewport while
the distant target line was still fading in over 400 ms. The overlay consequently
showed blank frames for roughly 300-500 ms even though its internal active index
and playback position were correct.

The fix preserves animation only for an adjacent, naturally advancing line. A
position jump of at least 1.5 seconds or an index jump larger than one now snaps
to the target visual state. The spring and opacity implementation itself is
unchanged.

## Recorded results

| Recording | Scenario | Result |
|---|---|---:|
| `visual-round-1` | Natural English lyrics plus seek and track controls | 13/13 handoffs |
| `visual-round-2` | Rapid track changes and lyric-loading messages | 11/11 handoffs |
| `visual-round-3` | Chinese natural lyrics and rapid seeks before the fix | 10/14; blank frames reproduced |
| `visual-round-4` | Targeted rapid-seek regression after the fix | 17/17 handoffs |
| `visual-round-5` | Post-fix seek, pause, track-change, and loading-state mix | 16/16 handoffs |
| `visual-round-6` | Six requested pause/resume cycles | 5 uninterrupted audited pairs, 0.000 ms maximum jump |

One of the six requested pause/resume pairs in round 6 was excluded by the
existing audit because another playback event occurred within its pair. Every qualifying
pair measured exactly 0.000 ms, and the contact sheet retained the same lyric
without a blank or old-line frame.

The final post-fix visual total is 33/33 OCR-verifiable handoffs across rounds 4
and 5. Natural line changes appeared between 100 ms early and exactly on their
timestamp. Discontinuity changes settled within 200 ms. Both final recordings
had `TIMELINE_DIAGNOSTICS_OK` state-machine audits.

## Reproduction

Start the diagnostic build and recorder:

```powershell
./scripts/Start-PlaybackDiagnostics.ps1 `
  -DiagnosticsPath ./artifacts/diagnostics/visual.jsonl
./scripts/Start-VisualDiagnosticsCapture.ps1 `
  -VideoPath ./artifacts/diagnostics/visual.mkv `
  -DurationSeconds 60 `
  -FrameRate 30
```

After exercising Apple Music, run the frame/log verifier:

```powershell
python ./scripts/Analyze-VisualDiagnostics.py `
  --video ./artifacts/diagnostics/visual.mkv `
  --log ./artifacts/diagnostics/visual.jsonl `
  --manifest ./artifacts/diagnostics/visual.capture.json `
  --output-dir ./artifacts/diagnostics/visual-analysis
```

The analyzer writes `visual-report.json`, `visual-report.md`, OCR evidence frames,
and a full-desktop contact sheet. A passing run exits successfully only when all
OCR-verifiable handoffs meet the timing threshold without reverting to an old
line before the next legitimate transition.

Since the overlay now requests frames only while a line transition animates,
`ui.visual-frame` records appear during transitions and stop once the springs
settle (marked by `ui.visual-settled`). The analyzer reads the latest frame
before each boundary, so idle periods need no frames.

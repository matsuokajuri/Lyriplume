# Playback clock phase calibration

Apple Music for Windows publishes its playback position to the system media
session in whole seconds only. The overlay needs it to a few hundredths of a second.
This describes how the missing part is recovered, and the measurements behind it.
The recordings and logs they were taken from are not part of the repository.

## Publication timing reveals the phase

The obvious reading is that a report `r` means progress in `[r, r + 1)` at
publication time. Recorded logs contradict that. Comparing every steady report
with the local clock (`predicted - raw`) shows:

- Apple Music publishes steady progress from a timer with a period of about
  **1.029 s** (median 1028-1030 ms in every segment), not 1.000 s.
- Each steady report is about **one second stale**: `truth(t) = r + lag + phase`,
  with `phase` in [0, 1) s. LastUpdatedTime is only 2-6 ms (median 3.5 ms) before our
  callback, so the staleness is in the published value, not in delivery.
- Because the period exceeds one second, `phase` rises ~29 ms per tick and wraps
  every ~35 ticks, skipping one integer (for example 22 -> 24). The report right
  after a skip has `phase` ~0, so `predicted - raw - lag` there equals the local
  clock error. Successive skips in one segment agree within ~10-15 ms.

Calibration against the native lyric view: same-screen recordings of both gave
native/overlay motion pairs for 18 segments whose local-clock error ranges from
1.4 s late to 1.5 s early. Aligning each video with the log by its overlay line
changes (max alignment residual 34 ms), `lag = post-skip(predicted - raw) - videoError`
gives **990 ms ± 29 ms (1 sigma)** across all 18 segments. The implementation uses
1.000 s. Replaying 2667 qualifying reports from every recent log found no report
violating either bound below by more than 40 ms.

Reports right after a Playing edge, track change or seek are different: the first
one or two are fresher (up to ~350 ms), followed by a ~2 s gap. They are excluded by
using only reports that are both preceded and followed by an ordinary tick
(0.8-1.3 s apart, +1 or +2 s).

Implementation (`PublishedPositionPhaseTracker`, used by `AppleMusicPlaybackSource`):

- Each qualifying report gives an upper bound on the playback origin
  (`t - r - lag`, never violated by late delivery) and, via the minimum of three
  consecutive reports, a lower bound (`... - 1 s`).
- After a skip, the post-skip reports (slope-compensated, up to 3 ticks) give a
  tight estimate. The local clock is moved there by a bounded 0.9x-1.1x slew, so
  the position stays monotonic and the overlay never steps back a line;
  corrections of 600 ms or more jump. Before the first skip, the clock is moved
  only when it lies outside the bounds (to the centre of the feasible interval).
- Phase evidence is discarded at every state edge, seek, track change and
  detected stall. Audio-edge start/resume estimates still provide the initial
  position; the tracker corrects them within one skip cycle (<= ~36 s).

Test coverage (`tests/AppleMusicDesktopLyrics.Core.Tests`, run with `dotnet test`):
three recorded
segments must match the video within 60 ms (-96/-80, +230/+280, -1374/-1347 ms),
and synthetic end-to-end runs (jittered 1.029 s timer, late deliveries) from
+400, -300, +1500 ms and mid-track attach (-1440 ms) must converge to within
40 ms with the slew rate checked. The Probe keeps live tools:
`--replay-clock-phase <log>` reports per-segment estimates for a diagnostics log,
and `--watch-playback-clock <seconds> <log>` runs the playback clock headless
against the live session. The watch mode has no UI Automation or audio-activity
observer (those live in the WPF app), so its start/resume anchors are the
status-edge fallbacks; the published-phase tracking is the same as in the app.

Limits: the 1.029 s period is an observed property of Apple Music 1.179x on one
machine. If the timer period became exactly 1 s, skips would stop and only the
bounds would apply. A track shorter than one skip cycle, or one with frequent
seeks, relies on the bounds and the audio-edge estimates.

### Coarse anchors (attaching mid-track)

The overlay can be started in the middle of a song. With Apple Music paused at
24 s, for example, the lyrics used to stay late for a while after resuming.
A paused report is floor(progress), so the attach anchor 24.000 was up to 1 s
late, and the tracker only corrected clocks *outside* the feasible interval
until the first skipped integer (up to ~36 s).

Anchors taken from a whole-second report (attaching, report-based re-anchors and
playing seeks) are now marked coarse:

- Attaching while paused starts at `raw + 0.5 s`; attaching while playing at
  `raw + age + 1.5 s` (one second stale plus half the unknown fraction) when
  `raw >= 2 s`.
- While coarse and before a skip is seen, each qualifying publication re-centres
  the clock on the feasible interval (using `upper - 1 s` until a robust lower
  bound exists), when it is off-centre by more than a quarter of the width.
- A skip-based estimate clears the flag. Track starts (audio-edge estimates) and
  paused seeks to the slider's whole second are not coarse.
- Corrections that move the clock forward by 250 ms or more now jump; backward
  corrections still slew (0.9x) up to 600 ms so an earlier line never reappears.

`AttachWhilePausedConvergesAfterResume` replays this case (paused fractions
0.05/0.5/0.95, publisher reporting floor(progress one second earlier), frozen
while paused): the error stays within 550 ms from the resume, within 400 ms
after ~8 s and within 40 ms at the end.

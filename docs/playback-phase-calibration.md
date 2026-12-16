# Playback clock phase calibration

## Reproduction evidence

The user reproduction is recorded in
`artifacts/diagnostics/playback-repro-20261113-213946.jsonl`.
The reported symptom is a varying 0--1 second lag against both vocals and Apple
Music's native lyrics; pause/resume did not reliably remove it.

- --:--:--: after a track change, the advance gate adopted the observed
  whole-second position 1000 ms as an exact clock anchor.
- --:--:--: the next raw report jumped from 17000 to 19000 ms; the local
  clock was 18493.53 ms. The approximately 509 ms correction was ignored.
- --:--:--: the paused report changed to 33000 ms while the preserved local
  position was 32098.24 ms. The 901.76 ms difference was ignored, and that local
  anchor was retained on resume.
- Before --:--:--, the 22 animated line changes were dispatched 0.7--39.1 ms
  after the application's own animation threshold (mean 19.5 ms). This does
  not establish audio/visual synchrony, but does not indicate a one-second
  delay between the internal clock and the line-change request.

These observations establish that sub-second clock corrections were suppressed;
they do not establish the exact position of the audio device's output clock.

An independent interval calculation over the fixed reproduction window, assuming
truncated seconds, bounds the retained clock error to approximately 43--75 ms
for Wander, 535--566 ms after switching to Insomnia, and 413--440 ms after resume.
Thus this repair addresses an observed half-second clock error; the available
log does not explain every report of a full second of audio/visual latency.

## Repair

Keep the existing seek/echo and playback-advance guards. For normal playback,
treat an integer-second position as a quantized interval instead of a precise
anchor. Intersect consecutive position/time observations to estimate the
fractional phase. Only a sufficiently narrow, consistent interval is usable.
The estimator assumes the source truncates to whole seconds; an additional
provider-wide reporting delay cannot be recovered from these observations alone.

Apply a usable phase correction through a bounded continuous clock slew, with
clock rate between 0.9x and 1.1x, rather than snapping the position backwards or
adding a fixed global offset. Preserve the already-applied portion at each anchor
refresh. Clear samples and outstanding correction on pause/resume, track or
session replacement, and buffering/seek gates. The lyric animation is unchanged.

Diagnostics retain the unmodified source projection separately from the local
anchor and log estimated position, uncertainty, sample count and remaining slew.

## Verification and limits

`--verify-clock-phase` in the Probe runs offline cases with an independent
synthetic true clock: different fractional phases, periodic polling that skips
an integer, duplicate/out-of-order updates, isolated outliers, reset boundaries,
and a stalled zero position. It also checks the actual playback source's slew
for monotonicity, bounded rate, completion, and paused/waiting behavior.

The existing visual regression derives expected times from the same application
clock; its PASS result must not be presented as proof of alignment to audio.
Final visual acceptance remains manual. If the reported lag persists after a
high-confidence calibration, use an independent native-lyric or audio reference
to distinguish upstream reporting delay from lyric-file timing or presentation.

The repaired Release app was launched with
`artifacts/diagnostics/playback-phase-fixed-20261113-220227.jsonl`. At --:--:-- JST
it produced a usable estimate from four samples, with a remaining correction of
894.91 ms and estimated uncertainty of 53.92 ms. By --:--:-- the remaining
correction was zero. This confirms live integration and convergence of the
reported-position model, not manual acceptance of alignment to the vocals.

## Manual retest: not accepted (2026-11-13)

The user retested the running build and reported that the audio/visual lag was
unchanged. Do not treat convergence or the offline regression as a successful
fix for that symptom.

The fixed log's --:--:------:--:-- JST window shows:

- Track change at --:--:-- rebased to zero. The playback-advance gate released
  at --:--:-- with the observed whole-second value 1000 ms. There was no
  unexpected rebase in the following stable playback interval.
- The first phase estimate arrived at --:--:--: 25 samples, estimated
  uncertainty 53.23 ms, pending correction +302.97 ms. The pending correction
  reached zero at --:--:--. That is about 25.7 seconds to confidence after
  gate release, then 3.1 seconds to apply the correction, not immediate alignment.
- The pause/resume/pause sequence at --:--:----10.776 preserved the local
  fractional position near 37982 ms. During pause, raw reports advanced from
  37000 to 38000 and 39000 ms without changing that local anchor. Stable resume
  at --:--:-- retained 37982 ms. No track rebase occurred at resume.
- Fresh reports after resume were not immediately consistent with one phase.
  The first usable estimate was at --:--:-- (about 44.1 seconds after resume):
  39 samples, estimated uncertainty 50.56 ms, pending correction -118.09 ms.
  It reached zero at --:--:--. The log does not expose all rejected estimator
  states, so the absence of a calibration event does not mean no sampling.
- By --:--:--, the model held 64 samples, estimated uncertainty 48.21 ms and
  zero pending correction. This only establishes consistency with the source's
  quantized reports; it is not an independent measurement of the audio clock.

In that fixed window, 22 natural adjacent animated line changes and 9747
`ui.visual-frame` records gave these median delays from the line-change request:
first nonzero highlight opacity 15.9 ms; new/old highlight opacity crossover
126.3 ms; 90% highlight opacity 250.7 ms; 90% scroll displacement 275.9 ms
(maximum 284.4 ms). The stable scroll positions imply a 58 px line slot.
Requests preceded the application's lyric start by a median 165 ms, so median
90% scroll displacement was about 110 ms after that internal lyric start.
These are application visual-state samples, not actual screen-present timestamps
or an independent audio reference. They do not show a 500--1000 ms rendering
delay and do not justify changing the spring/easing parameters.

A separate metadata discrepancy was found: the selection event for `空心`
contained duration 258000 ms, while its cached Apple candidate 1662493126 has
duration 279002 ms. The subsequent `午後紅茶` selection event at --:--:--
contained 279000 ms. This is consistent with a previous track's duration being
read at the metadata boundary, but the log does not prove that a wrong lyric
version caused the reported sub-second lag. Do not reject the lyric file or add
an offset based only on this discrepancy.

Next diagnostic boundary: correlate rendered line transitions with an independent
native-lyric or audio reference. Keep the existing animation parameters unchanged;
do not label a small phase-estimator uncertainty as an absolute sync error bound.

## Native UI comparison (Computer Use, 2026-11-13)

At the user's explicit request, inspected the native Apple Music lyric panel and
the desktop overlay together, including normal playback, a pause/resume and a
playing track switch. No animation parameters or offsets were changed.

The strongest observation is a **stable paused mismatch**, not a transition
screenshot:

- `習慣失戀`, cached Apple song ID 756564663, album `Hopelessly Romantic Collection`.
- Pause request at --:--:-- JST; the source processed pause at --:--:--.
  Local position froze at 150980.6781 ms; the final raw paused position was
  151000 ms. Before pause, the estimator had 63 samples, uncertainty 35.6673 ms
  and zero pending correction.
- The paused screenshot captured by the Computer Use call ending at --:--:--
  still showed native line `L307` highlighted, while the overlay highlighted
  `L306` and showed `L307` only as its next line. The pause eliminated an
  unfinished animation as an explanation for this particular mismatch.
- The cached line-timed TTML starts `L307` at 151636 ms: 655.322 ms after the
  preserved local position, or 475.322 ms after the overlay's 180 ms anticipation
  threshold. This is a file/local-clock discrepancy at an observed native line
  state, **not** a measured absolute audio-clock error or a justified fixed offset.
- Resume request at --:--:--; the source resumed at --:--:-- preserving
  150980.6781 ms. No `calibrate-quantized-phase` event appeared before switching
  tracks at --:--:-- (about 69 seconds later). Zero pending correction alone
  therefore must not be described as successful calibration after resume.

Playing switch to `空心` (1662493126): the advance gate released at --:--:--.
First phase estimate at --:--:-- used 27 samples with uncertainty 107.486 ms
and pending correction +177.677 ms. The native lyric panel visibly used word
filling while the cached TTML declares line timing. Production `FetchSongAsync`
requests both `lyrics` and `syllable-lyrics` but currently prefers `lyrics`.
Compare the two returned timelines before attributing the difference solely to
the playback clock or altering that preference.

The read-only `--compare-apple-lyrics` Probe subsequently fetched both
relationships through the existing authorization/request path, without writing
the user's lyric cache:

- 1662493126: Line and Word variants each contain 32 matched paragraphs; all
  paragraph-start differences are 0 ms. Word-variant first span starts also
  equal their paragraph starts.
- 756564663: both variants are Line, each with 51 matched paragraphs; all
  paragraph-start differences are 0 ms and neither supplies timed spans.

Thus choosing the other relationship would not fix the observed line-switch
delay for these two IDs. The exact native playback position/highlight lead remains
unmeasured; do not conclude from the paused mismatch alone that a particular
fixed clock offset is correct.

Computer Use state capture took about 3.1 seconds per call and exposes no precise
per-layer capture timestamp here. Dynamic screenshots can identify a mismatch,
but they cannot measure a 0.5-second latency reliably. Do not infer a numeric
native/overlay offset from request/return times. The stable paused observation
does not have that timing ambiguity. Playback was resumed and the native lyric
panel was left open.

## Continuous native comparison and resume regression (2026-11-13, late session)

Used Computer Use to operate VLC's existing desktop-capture UI and Apple Music.
The local recording `artifacts/diagnostics/native-comparison-20261113.mp4` is
189.115 seconds at 3440x1440 (encoded 50 fps; capture requested 30 fps). It includes
resume of Apple song 542593735 and a playing switch to 1662493126. The reference
and overlay are present in the same recorded desktop frames; unlike sequential
Computer Use snapshots this establishes their ordering within one frame stream.

This run **failed visual acceptance**. Around video 58.8--60.8 seconds the native
panel changes from line 7 to line 8 before the overlay. A 200ms-spaced contact
sheet is `artifacts/diagnostics/native-58-62-contact.png`. Do not interpret this
as a precise audio offset or claim the phase-estimator-only patch solved sync.

The corresponding log is `playback-native-acceptance-20261113.jsonl`. Resume at
--:--:-- JST starts the local clock at 40000ms, but native/SMTC position remains
40000ms at --:--:--. The local clock reaches 44975ms against a fresh repeated
43000ms at --:--:--, then treats 44000ms at --:--:-- as a backward seek. Its
advance gate restarts at 45000ms on --:--:--, followed by a 47000ms report when
the local prediction is only 45952ms. That sub-1.5s error is ignored until phase
convergence at --:--:--; correction initially exceeds 1100ms. This is a distinct
resume-start / false-discontinuity issue, not an easing duration measurement.

Fix under test: a resume enters the same native-progress-advance gate as a seek,
holding the fractional paused position while comparing movement against the
reported integer baseline. The previous wait branch returned the baseline and
could discard the held fraction; it now holds `_positionAnchor`. No global
offset or easing change is used. This still requires another visual recording.

The estimator now also permits recovery from a conflicting old prefix using a
recent consecutive suffix that independently satisfies the existing confidence
criteria. Real resume replay: 66 eligible samples, first confidence after
38.980s, half-width 105.588ms, final half-width 66.169ms. This is only conditional
clock-model evidence, not a visual pass. Fresh repeated samples did not exist
in the original 69s resume window, so simply feeding duplicates cannot fix it.

A temporary 8s UIA burst in `playback-native-burst-20261113.jsonl` showed the
native progress RangeValue still changes in whole seconds, usually alongside
SMTC (occasionally a few milliseconds ahead); polling faster did not uncover a
fractional native time. The temporary burst and periodic observer telemetry are
removed from the final runtime to avoid diagnostic UIA overhead.

### Second native-video acceptance: still failing

`artifacts/diagnostics/native-comparison-resume-gate-20261113.mp4` records
101.962 seconds at 3440x1440 / 30fps. The corresponding log is
`playback-resume-gate-20261113.jsonl`. The new resume gate reduces the previous
approximately 1.9s transient, but does **not** establish synchronization.
Native/overlay motion-onset pairs in video seconds include 38.00/39.12,
48.04/49.12, 53.72/55.00, 59.84/60.88, 65.48/66.40, 71.28/72.16, and
77.16/78.00. Motion detection is approximate and must be checked against the
frames. `native-gate-48-50-contact.png` confirms native word highlighting while
the overlay still displays the preceding interlude. These recordings contain
no audio; do not describe this as an independently measured vocal-onset error.

The user-facing acceptance requirement remains **unmet**. A confident SMTC
phase estimate is only confidence within the assumed integer-position model,
not proof of correspondence to Apple's native lyrics or the audio clock.

Additional exclusions and limits:

- Native Share > Copy Link for the recorded `信心花舍` track exposes song ID
  542593735, exactly matching the cached Apple candidate. The local
  `track_offsets` table is empty, and Apple candidates bypass manual offsets.
- A temporary opt-in UIA inspection of `TimeBasedLyrics` visited its entire
  control-view subtree (43 nodes, 9 visible elements). The visible lines expose
  button Invoke/ScrollItem patterns, empty ItemStatus, and no TextPattern. This
  does not supply an independent current-line or fractional-time signal.
  Evidence: `native-uia-20261113.jsonl`. The temporary diagnostic code was
  removed after inspection; it is not a production synchronization dependency.
- Existing native WinMD declares `LyricsViewModel.CurrentTime`, `CurrentLine`,
  `LyricsSongInfo.LinesAtTime`, and a factory argument `animationDuration`.
  `LyricsView.xbf` includes `LyricsAnimationDuration`. Interface declarations
  alone do not establish a numeric pre-roll or the mapping from playback time.
  A bounded static cross-reference scan of the existing `AMP.UI.Views.dll`
  found the `LyricsAnimationDuration` key reference at VA 0x1800E34F0, but the
  nearby generic property/factory wrappers did not reveal the numeric duration.
  The copied DLL's version is unverified; this is not evidence of live timing.
- Cached TTML contains `leadingSilence=0.420` for 542593735 and `0.340` for
  756564663; 1662493126 has no such attribute yet shows the remaining lag too.
  Its exact runtime semantics are unverified, so no speculative subtraction
  has been applied.

No easing, 180ms presentation anticipation, global fixed offset, cache, or
authorization changes were made for these experiments.

Read-only inspection of the two existing native Apple Music ETL files produced
33,918 decoded events (0 reported lost), but the decoded span ends around
22:17 JST and does not cover either late-session comparison video. Their
messages use generic StringMessage fields. A full exact-keyword check of the
decoded StringMessage elements found no currentTime, playbackTime, elapsedTime,
or LyricsViewModel entries. A bounded generic position/currentPosition sample
did not expose an unambiguous numeric media clock. Do not claim that every
unstructured position event has been exhaustively interpreted. Derived evidence
is in `%TEMP%/AppleMusic_2026-11-13_review.xml` and
`%TEMP%/AppleMusic_2026-11-13_review_summary.txt`; these may contain unrelated
native log data and should not be published.

Final local verification for this iteration: full Release solution build,
7 projects, 0 errors/warnings; Probe `--verify-clock-phase` returns
`CLOCK_PHASE_OK`; `git diff --check` passes. These are not substitutes for the
failed native-video acceptance above. Temporary UIA instrumentation was removed
and the normal (non-diagnostic) WPF executable was relaunched; Computer Use
confirmed the overlay is visible alongside native lyrics. No commit or package
was made.

## 2026-11-14: known paused-anchor experiment

CU placed Apple Music's native slider at 13 seconds while paused on AGA's
`圓` (selected Apple ID 1443220614), then pressed Right to 14, 15, and 16.
Native stayed on interlude at 15 and highlighted the first line at 16, matching
the cached first line at 15.795. Left returned to 15 and native returned to
interlude. This does not support a blanket one-second native presentation lead.
Our existing paused coarse filter incorrectly held 15 at the native 16-second
seek, confirming a separate small-paused-seek defect.

The same-screen recording `native-paused-boundary-20261114.mp4` (53.419s) resumes
from the known paused 15-second point. Log: `paused-boundary-20261114.jsonl`.
Playing arrives at --:--:-- UTC (video approximately 18.067s). Native first
line begins around video 19.00s, about 0.93s later, consistent with the 15.795s
lyric boundary. First fresh system publication is only at --:--:-- (still
15000ms; UIA also 15000ms). The advance gate does not release until
--:--:-- (17000ms). Native has already reached the second line while the
overlay remains on interlude. `native-boundary-18-22.png` confirms the frames.

Native/overlay onset pairs after this gate include 24.72/25.68, 28.80/29.60,
34.56/35.44, 36.52/37.40, 40.40/41.24, 44.32/45.16, 49.80/50.64 video seconds.
This demonstrates delayed publication, not proof that audio was frozen until
the integer changed. A resumed clock must not blindly wait for that publication
or later slew its trusted epoch back to it. Buffering and small external seeks
remain ambiguous if only the same delayed/quantized source is available.

Native resource verification: the installed 1.1792.39942.0 `LyricsView.xbf`
defines `LyricsAnimationDuration` as `0:0:0.8`; its SHA-256 matches the existing
extracted XBF. Static tracing confirms the view passes it to
`ILyricsViewModelFactory.CreateInstance`. This proves an 800ms animation duration,
not an 800ms clock offset; do not substitute it for a measured playback anchor.

## 2026-11-14: separate playback from progress publication

The wait-for-advance gate and publication-derived phase slew are removed from
production. `ApplyTimelineSnapshot` is a replayable boundary used by the actual
WinRT event path and the Probe. A Playing edge resumes the frozen fractional
anchor immediately at 1x. Normally advancing raw reports remain observations,
even when far behind the local clock. Discontinuities are inferred from changes
between distinct raw reports, not their absolute residual against the clock.
The estimator remains a diagnostic mathematical model, not an audio clock.

Each anchor records an epoch and origin (`reported-estimate`, `preserved-local`,
or `observed-seek-estimate`). None claims independent sample-accurate audio time.
Track changes create a fresh report-derived epoch. Concurrent older captures
cannot overwrite a newer playback-state snapshot. UIA query time is no longer
implicitly added to the observed seek target.

Stable paused +/-1-second changes can be applied when the native slider agrees,
including a quick reversal without requiring a second publication. Immediate
pause-edge adjacent-integer echoes preserve the fraction. Small paused changes
without a usable observer stay ambiguous instead of being declared confirmed.

Known limits: SMTC and the slider are correlated, coarse publication sources.
They cannot distinguish every real buffer stall, delayed publication, or small
external playing seek. Mid-track attachment inherits unknown initial phase;
preserving that epoch does not magically make it accurate. A compressed burst
of reports can still resemble a seek. Do not describe these heuristics as an
independent audio clock or use a confident model fit as visual acceptance.

Probe covers the recorded delayed resume sequence through the production
snapshot method, continuously lagging reports, fractional pause/resume, stable
paused seeks/reversals, pause-edge integer echoes, unavailable observer, playing
seeks, timestamp reordering, callback capture reordering, and mid-track attach.
CU confirms native and overlay both change on paused 15 -> 16 -> 15. Continuous
post-fix native comparison is being recorded as `native-local-epoch-20261114.mp4`
with `local-epoch-visual-20261114.jsonl`; do not infer a visual pass until the
motion boundaries in this recording are checked.

The 182.65s `native-local-epoch-20261114.mp4` now provides that check: the former
~0.8-1.0s lag is gone, but this intermediate build starts overlay motion early.
Example native/overlay threshold onsets are 27.20/26.84, 31.04/30.72,
40.80/40.48; after a second pause/resume, 88.80/88.16 and 95.52/95.00;
after a playing track switch, 152.08/151.64 and 165.76/165.24. Detection thresholds
are not equivalent for the two renderers: `local-epoch-first-contact.png` shows
native low-amplitude dots fading about 200ms before its motion threshold fires.
These numbers must not be applied as fixed compensation values.

An existing 180ms UI-only anticipation was still present in both frontends.
It has now been removed so the transition starts at the lyric timestamp; the
curve, duration and rendering control are unchanged. Next recording:
`native-no-lead-20261114.mp4`, log `no-lead-visual-20261114.jsonl`.

That 122.70s no-lead recording initially aligns well: native/overlay motion
threshold pairs 30.24/30.20, 37.68/37.68, 44.56/44.48, 51.32/51.28,
58.40/58.16, 61.76/61.68, 68.12/68.04, 72.12/72.00, 75.92/75.72,
82.16/82.00. `no-lead-37-contact.png` confirms both views begin changing together.
However, subsequent repeated pause/resume in `native-repeat-resume-20261114.mp4`
again accumulates **early** overlay motion: 31.44/30.84, 45.04/44.44,
87.64/86.80, 95.24/94.56. Thus this intermediate status-edge-only clock is not
the final repair; do not call the repeated-resume gate passed.

The independent read-only `AudioProbe` locates the session in the installed
Apple Music package's `AMPLibraryAgent.exe`, not `AppleMusic.exe`. Main-process
only probing returned unavailable. The helper has multiple simultaneous
sessions, so aggregate activity rather than treating per-row Active/Inactive
alternation as a stream transition. It reads session state and peak values only,
not PCM, and never changes audio volume or endpoint configuration.

`applemusic-audio-helper-20261114.jsonl` shows first nonzero peak after two status
resume edges by 200.7ms and 196.9ms. Session Active itself precedes the first peak
and stays Active about 5s after pause; it is not an adequate clock gate. Peaks
also persist about 130ms after pause (render/fade/meter tail), so do not blindly
use sound disappearance as the pause position.

The next implementation uses a bounded audio-resume observation only when the
same stream was audible immediately before pausing and is silent at resume.
A new nonzero peak supplies the observed resume boundary. If unavailable or
still silent after 750ms, it restores the original status-edge epoch, including
elapsed time; it does not apply a fixed 750ms delay or wait for the next vocal.
Initial attach, already-audible rapid toggles and silent-before-pause paths use
the existing status fallback. This remains activity evidence, not a precise
track-relative audio API; real visual verification is required again.

## Later 2026-11-14 visual checks and rejected startup experiment

`native-audio-edge-20261114.mp4` separates two cases. A fresh playing track
start still leads native motion by about 0.5-0.7s (native/overlay 36.20/35.68,
40.08/39.56). After an explicit paused 15s anchor, consecutive changes align:
148.20/148.24, 152.24/152.20, 158.04/158.04, 163.84/163.92; a later pause/resume
also aligns (202.64/202.72, 209.64/209.68, 224.24/224.32). The known-anchor
contact sheet confirms the simultaneous motion visually. An intermediate
commentary blamed a 750ms fallback for this run; the frames refute that claim.

The log also exposed a real metadata/timeline race: a new raw0 report was
accepted at --:--:-- UTC, then RebasePositionForTrackChange overwrote its
baseline with an older raw10 snapshot. Rebase now checks capture order and the
accepted timeline timestamp under the position lock. Old captures cannot
overwrite a newer pause or a new track report, even if UIA is unavailable.

Do not read the initial raw31 at pause as 2.56s audio lead: raw32 and raw33
followed within about 5ms. That is publication catch-up, not independent phase.

An experimental new-track-only first raw1 bootstrap was tried and REJECTED.
`native-track-bootstrap-20261114.mp4` shows native/overlay 33.12/34.44,
38.84/40.24, 48.68/50.00: it makes playback about 1.3s late because even the
first raw1 publication can arrive several seconds after metadata zero. The
production experiment was removed, not hidden behind passing replay tests.

The next bounded experiment uses a new audio onset only when a confirmed track
change is near zero and the session is currently silent. It preserves coarse
position at onset rather than equating all first sound with track zero, and
falls back after 2s if unavailable/silent. It remains an estimate, particularly
for leading silence or missed session transitions. Pending visual recording:
`native-track-audio-edge-20261114.mp4`, log `track-audio-edge-20261114.jsonl`.

That recording is not a full pass. On 必杀技 the first peak occurred 2.378s
after metadata, outside the 2s observation window; fallback left overlay early
by about 1.4s (39.84/38.44, 47.24/45.96, 61.00/59.48). On 圓 a new peak was
observed after607ms and the overlay was late by about240ms (105.16/105.40,
109.08/109.32, 137.84/138.12). After pause/resume, differences shrank to about
40-120ms (169.72/169.84, 180.56/180.60, 200.64/200.72). Contact sheets confirm
these visual differences. A peak is content-dependent, not inherently track
zero. Further inspection will distinguish per-session Active edges from peaks;
do not promote this startup heuristic to a proven exact source.

`session-start-20261114.jsonl` adds a SHA-256-prefix session key (never raw session
identifier). One matching helper session stays inactive; the other transitions
inactive/active on track changes. From paused to 圓: a 16ms preflight Active
edge at--:--:-- UTC immediately returns inactive; metadata rebase at51.106;
the real sustained Active edge at51.215. Playing switch to 必杀技: Inactive at
--:--:--, metadata at54.778, Active at55.131. Unlike content peaks, stream
activity can represent leading silence. Peaks were zero throughout this capture,
despite Active and progressing native lyrics; do not treat zero peak as proof
that playback is stalled. A new startup experiment requires sustained Active
for100ms, then backdates to that edge (no fixed100ms clock delay). Ordinary
pause/resume still cannot use Active, because it can linger after pause.

The earlier Apple ETL was exhaustively rechecked (33,918 events /32,812 string
messages). A naive substring scan suggested37 `currentPosition` hits; strict
field-boundary parsing found no actual CurrentPosition field.36 were
`CurrentPositionMaximum` (range/duration-like numbers), not playback position.
No hostTime/renderTime/CMTime clock field was found. Do not use those numbers
as a high-resolution pause anchor. Converter timezone text `+08:59` is also not
a trustworthy wall-clock reference without normalization.

## Sustained stream-start visual evidence

`native-stream-start-20261114.mp4` records playing switches to 必杀技 and 圓,
then pause/resume on each. `stream-start-20261114.jsonl` confirms the startup
gate used the sustained Active edge, not the later first peak or raw1 report.
Native/overlay motion threshold pairs include:

- 必杀技 after switch: 40.08/40.04, 47.60/47.48, 54.36/54.24, 61.16/61.08.
- After resume: 88.16/88.08, 91.68/91.60, 98.00/97.96, 102.00/101.92.
- 圓 after switch: 148.48/148.44, 152.48/152.36, 158.24/158.24,
  160.28/160.20, 168.04/167.96, 173.56/173.48.
- After resume: 219.52/219.56, 230.16/230.12, 234.36/234.32,
  241.16/241.12, 245.04/245.08, 252.76/252.76.

Contact sheets `stream-start-first-song.png`, `stream-start-second-song.png`,
and `stream-start-resume.png` were visually inspected. The former 0.5-1.0s
whole-line lag is absent in these cases. This is not a millisecond-accurate
audio measurement: the video has no audio, different renderers cross the
motion threshold differently, and a few threshold pairs differ by about240ms.
Do not turn these differences into a global offset.

Before final integration, deterministic review found two additional boundaries:
paused metadata preceding Playing must retain one pending startup observation;
rapid pause during an unresolved startup gate must restore the same saved
position plus elapsed time used by timeout. A normal resume must also not
manufacture a new raw-zero report that misidentifies an old Active edge.
Those paths are covered separately by replay tests and a final visual run.

### Final integrated run: residual phase remains, not a full visual pass

`native-final-stream-start-20261114.mp4` includes paused -> new 圓, playing
switch -> 必杀技, and pause/resume of 必杀技. All replay checks pass
(`CLOCK_PHASE_OK`), including the event-order and rapid-pause boundaries.
The production app was rebuilt successfully and was used for this recording.

The previous persistent late clock is absent, but the final recording shows
remaining early motion in some transitions: native/overlay 69.00/68.56,
91.44/91.16, 98.76/98.64, 105.56/105.44; after resume 123.56/123.28,
130.44/130.20, 133.96/133.72, 140.28/140.04, 144.44/144.04.
`final-switch-contact.png` and `final-resume-contact.png` were inspected and
confirm the early transition, not merely a threshold-reporting artifact.
Therefore the result is a substantial partial repair, NOT an exact native-sync
visual pass. Do not claim all tested transitions fall within120ms.

Confirmed scope: stale rebase races, delayed integer publication re-anchoring,
fractional pause/resume loss, startup/resume event ordering, and stale audio
edges now have deterministic guards. Remaining limitation: public session
Active/peak evidence is not a track-relative render clock. Do not use a fixed
200-400ms correction to erase this failed acceptance. Mid-track initial attach,
missing activity, leading silence and gapless starts still use estimates.

No process memory/injection or PCM capture was introduced. No commit or installer
was created for this unfinished visual-precision work.

## 2026-12-17: publication timing reveals the phase

All earlier estimators assumed a report `r` means progress in `[r, r + 1)` at
publication time. The recorded logs contradict that. Re-reading every steady
`preserve-local-clock` report against the local clock (`predicted - raw`) shows:

- Apple Music publishes steady progress from a timer with a period of about
  **1.029 s** (median 1028-1030 ms in every segment), not 1.000 s.
- Each steady report is about **one second stale**: `truth(t) = r + lag + phase`,
  with `phase` in [0, 1) s. LastUpdatedTime is only 2-6 ms (median 3.5 ms) before our
  callback, so the staleness is in the published value, not in delivery.
- Because the period exceeds one second, `phase` rises ~29 ms per tick and wraps
  every ~35 ticks, skipping one integer (for example 22 -> 24). The report right
  after a skip has `phase` ~0, so `predicted - raw - lag` there equals the local
  clock error. Successive skips in one segment agree within ~10-15 ms.

Calibration against the native lyric view: the same-screen recordings above have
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

Test coverage (`tests/AppleMusicDesktopLyrics.Core.Tests`, run with `dotnet test`;
these replaced the Probe's former `--verify-clock-phase`): three recorded
segments must match the video within 60 ms (-96/-80, +230/+280, -1374/-1347 ms),
and synthetic end-to-end runs (jittered 1.029 s timer, late deliveries) from
+400, -300, +1500 ms and mid-track attach (-1440 ms) must converge to within
40 ms with the slew rate checked. The Probe keeps live tools:
`--replay-clock-phase <log>` reports per-segment estimates for a diagnostics log,
and `--watch-playback-clock <seconds> <log>` runs the playback clock headless
against the live session. The watch mode has no UI Automation or audio-activity
observer (those live in the WPF app), so its start/resume anchors are the
status-edge fallbacks; the published-phase tracking is the same as in the app.

The earlier `QuantizedPlaybackPhaseEstimator` (and its tests) were removed: it
assumed a report means progress in `[r, r + 1)` at publication time, which the
recordings above contradict.

Limits: the 1.029 s period is an observed property of Apple Music 1.179x on this
machine. If the timer period became exactly 1 s, skips would stop and only the
bounds would apply. A track shorter than one skip cycle, or one with frequent
seeks, relies on the bounds and the audio-edge estimates.

### Coarse anchors (attaching mid-track)

Field report after installing 1.1.0: the overlay was restarted while Apple Music
was paused at 24 s; after resuming, the lyrics stayed late for the ~25 s played.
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

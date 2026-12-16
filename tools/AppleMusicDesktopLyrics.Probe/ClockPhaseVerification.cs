using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using AppleMusicDesktopLyrics.Core.Services;

internal static class ClockPhaseVerification
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1.027);

    public static void Run()
    {
        var phaseResults = new[]
        {
            VerifyConvergence(0.05),
            VerifyConvergence(0.45),
            VerifyConvergence(0.9)
        };
        VerifyDuplicateAndOutOfOrderSamples();
        VerifySingleOutlierRecovery();
        VerifySmallSeekInvalidatesOldEpoch();
        VerifyLargeSeekDoesNotRebaseEpoch();
        var recordedRecovery = VerifyRecordedResumeRecovery();
        VerifyResetAndStaleness();
        VerifyInvalidInputsAreIgnored();
        VerifyFrozenZeroDoesNotEstimate();
        VerifyPlaybackSourceTimelineSnapshots();
        VerifyPlaybackSourceAudioActivityGate();
        VerifyTrackRebaseSnapshotGuards();
        VerifyTrackAudioObservationBoundaries();
        VerifyTrackRebaseCancelsOldAudioGates();
        var recordedPublicationPhase = VerifyRecordedPublicationPhase();
        var publishedPhaseCorrection = new[]
        {
            VerifyPublishedPhaseCorrection("early-400ms", TimeSpan.FromMilliseconds(400), 0.30),
            VerifyPublishedPhaseCorrection("late-300ms", TimeSpan.FromMilliseconds(-300), 0.62),
            VerifyPublishedPhaseCorrection("early-1500ms", TimeSpan.FromMilliseconds(1500), 0.05),
            VerifyPublishedPhaseCorrection("mid-track-attach", null, 0.45)
        };
        VerifyPublishedPhaseIgnoresStartupPublications();
        VerifyPublishedPhaseStallDropsOldBounds();
        VerifyPublishedPhaseResetsOnPause();

        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            status = "CLOCK_PHASE_OK",
            recordedPublicationPhase,
            publishedPhaseCorrection,
            publishedPhaseIgnoresStartupPublications = true,
            publishedPhaseStallDropsOldBounds = true,
            publishedPhaseResetsOnPause = true,
            phaseResults,
            duplicateAndOutOfOrderSamples = true,
            singleOutlierRecovery = true,
            smallSeekInvalidatesOldEpoch = true,
            largeSeekDoesNotRebaseEpoch = true,
            recordedRecovery,
            resetAndStaleness = true,
            invalidInputsIgnored = true,
            frozenZeroRejected = true,
            estimatorResultsAreDiagnosticsOnly = true,
            playbackSourceTimelineSnapshots = true,
            playbackSourceAudioActivityGate = true,
            trackRebaseSnapshotGuards = true,
            trackAudioObservationBoundaries = true,
            trackRebaseCancelsOldAudioGates = true
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    private static object VerifyConvergence(double initialPhaseSeconds)
    {
        var estimator = new QuantizedPlaybackPhaseEstimator();
        TimeSpan? firstReadyAt = null;
        int? sampleCountAtConvergence = null;
        QuantizedPlaybackPhaseEstimate latestEstimate = default;
        var rawPositions = new List<TimeSpan>();

        for (var index = 0; index < 64; index++)
        {
            var sampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * index);
            var truePosition = TimeSpan.FromSeconds(initialPhaseSeconds) + sampleTime;
            var rawPosition = FloorToWholeSecond(truePosition);
            rawPositions.Add(rawPosition);
            estimator.Observe(rawPosition, sampleTime);

            if (estimator.TryEstimate(sampleTime, out var estimate))
            {
                firstReadyAt ??= sampleTime;
                sampleCountAtConvergence ??= estimate.SampleCount;
                latestEstimate = estimate;
                AssertPositionError(
                    estimate.Position,
                    truePosition,
                    TimeSpan.FromMilliseconds(150),
                    $"phase {initialPhaseSeconds:F2} at {sampleTime}");
                if (estimate.Uncertainty > TimeSpan.FromMilliseconds(125))
                {
                    throw new InvalidOperationException(
                        $"phase {initialPhaseSeconds:F2} reported excessive uncertainty " +
                        $"({estimate.Uncertainty.TotalMilliseconds:F1}ms).");
                }
            }
        }

        if (firstReadyAt is null)
        {
            throw new InvalidOperationException(
                $"phase {initialPhaseSeconds:F2} did not converge within 64 samples.");
        }

        if (initialPhaseSeconds == 0.9
            && !rawPositions.Zip(rawPositions.Skip(1), (before, after) => after - before)
                .Any(delta => delta == TimeSpan.FromSeconds(2)))
        {
            throw new InvalidOperationException(
                "The 1.027-second sample sequence did not exercise a +2-second raw jump.");
        }

        return new
        {
            initialPhaseSeconds,
            sampleCountAtConvergence,
            firstReadyAfterSeconds = Math.Round(firstReadyAt.Value.TotalSeconds, 3),
            finalUncertaintyMilliseconds = Math.Round(
                latestEstimate.Uncertainty.TotalMilliseconds,
                3)
        };
    }

    private static void VerifyDuplicateAndOutOfOrderSamples()
    {
        var estimator = new QuantizedPlaybackPhaseEstimator();
        for (var index = 0; index < 48; index++)
        {
            var sampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * index);
            estimator.Observe(
                FloorToWholeSecond(TimeSpan.FromMilliseconds(450) + sampleTime),
                sampleTime);
        }

        var now = TimeSpan.FromTicks(SampleInterval.Ticks * 47);
        if (!estimator.TryEstimate(now, out var before))
        {
            throw new InvalidOperationException(
                "Estimator did not accept the baseline duplicate-time test samples.");
        }

        var duplicateTime = TimeSpan.FromTicks(SampleInterval.Ticks * 20);
        estimator.Observe(TimeSpan.FromSeconds(99), duplicateTime);
        if (!estimator.TryEstimate(now, out var afterDuplicate)
            || afterDuplicate.SampleCount != before.SampleCount
            || afterDuplicate.Position != before.Position)
        {
            throw new InvalidOperationException(
                "A repeated sample time was counted as additional evidence.");
        }

        var reorderedSampleTime = TimeSpan.FromMilliseconds(713);
        estimator.Observe(
            FloorToWholeSecond(TimeSpan.FromMilliseconds(450) + reorderedSampleTime),
            reorderedSampleTime);
        if (!estimator.TryEstimate(now, out var afterReordered)
            || afterReordered.SampleCount != before.SampleCount + 1)
        {
            throw new InvalidOperationException(
                "A distinct in-window out-of-order sample was not retained.");
        }

        AssertPositionError(
            afterReordered.Position,
            TimeSpan.FromMilliseconds(450) + now,
            TimeSpan.FromMilliseconds(150),
            "duplicate/out-of-order samples");
    }

    private static void VerifySingleOutlierRecovery()
    {
        var estimator = new QuantizedPlaybackPhaseEstimator();
        var outlierIndex = 20;
        for (var index = 0; index < 48; index++)
        {
            var sampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * index);
            var rawPosition = FloorToWholeSecond(TimeSpan.FromMilliseconds(450) + sampleTime);
            if (index == outlierIndex)
            {
                rawPosition += TimeSpan.FromSeconds(3);
            }

            estimator.Observe(rawPosition, sampleTime);
        }

        var now = TimeSpan.FromTicks(SampleInterval.Ticks * 47);
        if (!estimator.TryEstimate(now, out var estimate))
        {
            throw new InvalidOperationException(
                "A single whole-second outlier was not recoverable after eight samples.");
        }

        AssertPositionError(
            estimate.Position,
            TimeSpan.FromMilliseconds(450) + now,
            TimeSpan.FromMilliseconds(150),
            "single outlier");
        if (estimate.SampleCount != 47)
        {
            throw new InvalidOperationException(
                $"Expected one sample to be trimmed, got SampleCount={estimate.SampleCount}.");
        }
    }

    private static void VerifySmallSeekInvalidatesOldEpoch()
    {
        var estimator = new QuantizedPlaybackPhaseEstimator();
        const double initialPhaseSeconds = 0.45;
        for (var index = 0; index < 48; index++)
        {
            var sampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * index);
            estimator.Observe(
                FloorToWholeSecond(
                    TimeSpan.FromSeconds(initialPhaseSeconds) + sampleTime),
                sampleTime);
        }

        var oldNow = TimeSpan.FromTicks(SampleInterval.Ticks * 47);
        if (!estimator.TryEstimate(oldNow, out var oldEstimate))
        {
            throw new InvalidOperationException("Small-seek test did not first converge.");
        }

        var transitionIndex = -1;
        for (var index = 48; index < 56; index++)
        {
            var sampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * index);
            estimator.Observe(
                FloorToWholeSecond(
                    TimeSpan.FromSeconds(initialPhaseSeconds + 0.8) + sampleTime),
                sampleTime);
            if (!estimator.TryEstimate(sampleTime, out _))
            {
                transitionIndex = index;
                break;
            }
        }

        if (transitionIndex < 0)
        {
            throw new InvalidOperationException(
                "A +800ms epoch shift continued returning a high-confidence old estimate.");
        }

        var newEpochReady = false;
        QuantizedPlaybackPhaseEstimate newEstimate = default;
        var finalIndex = transitionIndex;
        for (var index = transitionIndex + 1; index < 112; index++)
        {
            var sampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * index);
            estimator.Observe(
                FloorToWholeSecond(
                    TimeSpan.FromSeconds(initialPhaseSeconds + 0.8) + sampleTime),
                sampleTime);
            finalIndex = index;
            if (estimator.TryEstimate(sampleTime, out newEstimate))
            {
                newEpochReady = true;
                AssertPositionError(
                    newEstimate.Position,
                    TimeSpan.FromSeconds(initialPhaseSeconds + 0.8) + sampleTime,
                    TimeSpan.FromMilliseconds(150),
                    "post-seek phase");
                break;
            }
        }

        if (!newEpochReady)
        {
            throw new InvalidOperationException(
                "Estimator did not reconverge on the new +800ms epoch.");
        }

        if (finalIndex - transitionIndex < 2
            || Math.Abs((newEstimate.Position - oldEstimate.Position).TotalMilliseconds) < 500)
        {
            throw new InvalidOperationException(
                "The new epoch estimate did not separate from the previous phase.");
        }
    }

    private static void VerifyLargeSeekDoesNotRebaseEpoch()
    {
        var estimator = new QuantizedPlaybackPhaseEstimator();
        const double initialPhaseSeconds = 0.45;
        for (var index = 0; index < 48; index++)
        {
            var sampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * index);
            estimator.Observe(
                FloorToWholeSecond(TimeSpan.FromSeconds(initialPhaseSeconds) + sampleTime),
                sampleTime);
        }

        var oldNow = TimeSpan.FromTicks(SampleInterval.Ticks * 47);
        if (!estimator.TryEstimate(oldNow, out _))
        {
            throw new InvalidOperationException("Large-seek test did not first converge.");
        }

        for (var index = 48; index < 112; index++)
        {
            var sampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * index);
            estimator.Observe(
                FloorToWholeSecond(TimeSpan.FromSeconds(initialPhaseSeconds + 3) + sampleTime),
                sampleTime);
            if (estimator.TryEstimate(sampleTime, out var estimate)
                && (estimate.Position
                    - (TimeSpan.FromSeconds(initialPhaseSeconds) + sampleTime)).Duration()
                    > TimeSpan.FromMilliseconds(150))
            {
                throw new InvalidOperationException(
                    $"A large seek was incorrectly adopted at sample {index}: " +
                    $"estimate={estimate.Position.TotalMilliseconds:F3}ms, " +
                    $"oldExpected={(TimeSpan.FromSeconds(initialPhaseSeconds) + sampleTime).TotalMilliseconds:F3}ms.");
            }
        }

        if (estimator.TryEstimate(TimeSpan.FromTicks(SampleInterval.Ticks * 111), out _))
        {
            throw new InvalidOperationException(
                "Large-seek samples produced a confident estimate instead of remaining uncertain.");
        }
    }

    private static object VerifyRecordedResumeRecovery()
    {
        const string relativePath = "artifacts/diagnostics/" +
            "playback-phase-fixed-20261113-220227.jsonl";
        var path = Path.Combine(Directory.GetCurrentDirectory(), relativePath);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                "The recorded pause/resume regression log required by this Probe is missing.",
                path);
        }

        var start = DateTimeOffset.Parse("2026-11-13T13:26:17.167Z");
        var end = DateTimeOffset.Parse("2026-11-13T13:27:25.823Z");
        var samples = new List<RecordedPhaseSample>();
        foreach (var line in File.ReadLines(path))
        {
            if (!line.Contains("playback.anchor", StringComparison.Ordinal))
            {
                continue;
            }

            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var timestamp = DateTimeOffset.Parse(root.GetProperty("timestampUtc").GetString()!);
            if (timestamp < start || timestamp > end
                || !root.TryGetProperty("data", out var data))
            {
                continue;
            }

            var eventName = root.GetProperty("eventName").GetString();
            if (eventName != "playback.anchor"
                || GetString(data, "decision") != "ignore-coarse"
                || !GetBoolean(data, "isPlaying")
                || !GetBoolean(data, "hasFreshTimeline")
                || GetBoolean(data, "rawPositionRepeated")
                || !TryGetDouble(data, "rawPositionMilliseconds", out var rawMilliseconds)
                || !TryGetString(data, "timelineUpdatedTime", out var updatedText))
            {
                continue;
            }

            samples.Add(new RecordedPhaseSample(
                TimeSpan.FromMilliseconds(rawMilliseconds),
                DateTimeOffset.Parse(updatedText)));
        }

        if (samples.Count != 66)
        {
            throw new InvalidOperationException(
                $"Expected 66 fresh resume observations in the recorded window; found {samples.Count}.");
        }

        var firstSampleTime = samples[0].UpdatedTime;
        var estimator = new QuantizedPlaybackPhaseEstimator();
        QuantizedPlaybackPhaseEstimate? firstEstimate = null;
        QuantizedPlaybackPhaseEstimate? lastEstimate = null;
        TimeSpan? firstEstimateAt = null;
        for (var index = 0; index < samples.Count; index++)
        {
            var sample = samples[index];
            var sampleTime = sample.UpdatedTime - firstSampleTime;
            estimator.Observe(sample.RawPosition, sampleTime);
            if (estimator.TryEstimate(sampleTime, out var estimate))
            {
                firstEstimate ??= estimate;
                firstEstimateAt ??= sampleTime;
                lastEstimate = estimate;
            }
        }

        if (firstEstimate is not { } recovered || firstEstimateAt is not { } recoveryTime)
        {
            throw new InvalidOperationException(
                "The estimator did not recover a confident phase from the recorded resume window.");
        }

        var finalSampleTime = samples[^1].UpdatedTime - firstSampleTime;
        if (!estimator.TryEstimate(finalSampleTime, out var finalEstimate))
        {
            throw new InvalidOperationException(
                "The recorded phase estimate was lost again before the end of the resume window.");
        }

        if (recovered.Uncertainty > TimeSpan.FromMilliseconds(125))
        {
            throw new InvalidOperationException(
                $"Recorded resume recovery uncertainty exceeded 125ms: " +
                $"{recovered.Uncertainty.TotalMilliseconds:F3}ms.");
        }

        return new
        {
            log = Path.GetFileName(path),
            sampleCount = samples.Count,
            firstConfidenceAfterSeconds = Math.Round(recoveryTime.TotalSeconds, 3),
            sampleCountAtFirstConfidence = recovered.SampleCount,
            firstUncertaintyMilliseconds = Math.Round(recovered.Uncertainty.TotalMilliseconds, 3),
            finalEstimateUncertaintyMilliseconds = Math.Round(
                finalEstimate.Uncertainty.TotalMilliseconds,
                3),
            remainedConfidentAfterFirstEstimate = lastEstimate is not null
        };
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.String
                ? property.GetString()
                : null;

    private static bool GetBoolean(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.True;

    private static bool TryGetDouble(JsonElement element, string name, out double value)
    {
        value = default;
        return element.TryGetProperty(name, out var property)
            && property.TryGetDouble(out value);
    }

    private static bool TryGetString(JsonElement element, string name, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(name, out var property)
            || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = property.GetString()!;
        return true;
    }

    private readonly record struct RecordedPhaseSample(
        TimeSpan RawPosition,
        DateTimeOffset UpdatedTime);

    private static void VerifyResetAndStaleness()
    {
        var estimator = new QuantizedPlaybackPhaseEstimator();
        for (var index = 0; index < 48; index++)
        {
            var sampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * index);
            estimator.Observe(
                FloorToWholeSecond(TimeSpan.FromMilliseconds(900) + sampleTime),
                sampleTime);
        }

        var previousNow = TimeSpan.FromTicks(SampleInterval.Ticks * 47);
        if (!estimator.TryEstimate(previousNow, out var previousEstimate))
        {
            throw new InvalidOperationException("Reset test did not first converge.");
        }

        estimator.Reset();
        if (estimator.TryEstimate(previousNow, out _))
        {
            throw new InvalidOperationException("Reset retained a previous phase estimate.");
        }

        for (var index = 0; index < 48; index++)
        {
            var sampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * index);
            estimator.Observe(
                FloorToWholeSecond(TimeSpan.FromMilliseconds(50) + sampleTime),
                sampleTime);
        }

        var newNow = TimeSpan.FromTicks(SampleInterval.Ticks * 47);
        if (!estimator.TryEstimate(newNow, out var newEstimate))
        {
            throw new InvalidOperationException("Estimator did not reconverge after Reset.");
        }

        AssertPositionError(
            newEstimate.Position,
            TimeSpan.FromMilliseconds(50) + newNow,
            TimeSpan.FromMilliseconds(150),
            "post-reset phase");
        if (Math.Abs((newEstimate.Position - previousEstimate.Position).TotalMilliseconds)
            < 500)
        {
            throw new InvalidOperationException(
                "The post-reset result appears to have reused the prior phase anchor.");
        }

        if (estimator.TryEstimate(newNow + TimeSpan.FromMilliseconds(3001), out _))
        {
            throw new InvalidOperationException("A stale sample set remained estimateable.");
        }
    }

    private static void VerifyInvalidInputsAreIgnored()
    {
        var estimator = new QuantizedPlaybackPhaseEstimator();
        for (var index = 0; index < 3; index++)
        {
            var sampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * index);
            estimator.Observe(
                FloorToWholeSecond(TimeSpan.FromMilliseconds(350) + sampleTime),
                sampleTime);
        }

        var fourthSampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * 3);
        estimator.Observe(TimeSpan.FromMilliseconds(-1), fourthSampleTime);
        estimator.Observe(TimeSpan.FromMilliseconds(3500), fourthSampleTime);
        if (estimator.TryEstimate(fourthSampleTime, out _))
        {
            throw new InvalidOperationException(
                "A negative or non-integral raw position was accepted as evidence.");
        }

        for (var index = 3; index < 48; index++)
        {
            var sampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * index);
            estimator.Observe(
                FloorToWholeSecond(TimeSpan.FromMilliseconds(350) + sampleTime),
                sampleTime);
        }

        var finalSampleTime = TimeSpan.FromTicks(SampleInterval.Ticks * 47);
        if (!estimator.TryEstimate(finalSampleTime, out var estimate)
            || estimate.SampleCount != 48)
        {
            throw new InvalidOperationException(
                "A valid whole-second position within the 1ms tolerance was rejected " +
                "or invalid inputs were retained as evidence.");
        }

        AssertPositionError(
            estimate.Position,
            TimeSpan.FromMilliseconds(350) + finalSampleTime,
            TimeSpan.FromMilliseconds(150),
            "valid inputs after rejected observations");
    }

    private static void VerifyFrozenZeroDoesNotEstimate()
    {
        var estimator = new QuantizedPlaybackPhaseEstimator();
        for (var index = 0; index <= 24; index++)
        {
            var sampleTime = TimeSpan.FromMilliseconds(index * 500);
            estimator.Observe(TimeSpan.Zero, sampleTime);
            if (estimator.TryEstimate(sampleTime, out _))
            {
                throw new InvalidOperationException(
                    "A frozen zero position produced a usable phase estimate.");
            }
        }
    }

    private static void VerifyPlaybackSourceTimelineSnapshots()
    {
        var observer = new FakePositionObserver();
        using var source = new AppleMusicPlaybackSource(observer);
        var wallStart = DateTimeOffset.Parse("2026-11-14T00:00:00Z");
        const long clockStart = 1_000_000_000;

        ApplySnapshot(source, TimeSpan.FromSeconds(15), wallStart, false, true,
            clockStart, TimeSpan.Zero);
        var pausedPosition = InvokeGetAnchoredPosition(source, clockStart);
        ApplySnapshot(source, TimeSpan.FromSeconds(15), wallStart, true, true,
            clockStart, TimeSpan.Zero);

        // Recorded resume sequence: status edge at 15, then a repeated 15-second
        // publication at +2.14s and the first new timestamp (17) at +3.44s.
        var at2140 = clockStart + ToStopwatchTicks(TimeSpan.FromMilliseconds(2140));
        ApplySnapshot(source, TimeSpan.FromSeconds(15), wallStart.AddMilliseconds(2100), true, false,
            at2140, TimeSpan.FromMilliseconds(40));
        AssertNear(
            InvokeGetAnchoredPosition(source, at2140),
            pausedPosition + TimeSpan.FromMilliseconds(2140),
            TimeSpan.FromMilliseconds(2),
            "resume must advance 1x before the timeline publishes progress");

        var at3440 = clockStart + ToStopwatchTicks(TimeSpan.FromMilliseconds(3440));
        ApplySnapshot(source, TimeSpan.FromSeconds(17), wallStart.AddMilliseconds(3200),
            true, false, at3440, TimeSpan.FromMilliseconds(240));
        AssertNear(
            InvokeGetAnchoredPosition(source, at3440),
            pausedPosition + TimeSpan.FromMilliseconds(3440),
            TimeSpan.FromMilliseconds(2),
            "the first advanced raw sample must not re-anchor the local clock");

        // Keep reporting a position increasingly behind local time. These normal
        // integer changes are observations, not a phase correction signal.
        foreach (var (elapsedMs, rawSeconds) in new[]
        {
            (4440, 18), (5440, 19), (6440, 20), (7440, 21), (8440, 22)
        })
        {
            var now = clockStart + ToStopwatchTicks(TimeSpan.FromMilliseconds(elapsedMs));
            ApplySnapshot(source, TimeSpan.FromSeconds(rawSeconds),
                wallStart.AddMilliseconds(elapsedMs - 40), true, false,
                now, TimeSpan.FromMilliseconds(40));
            AssertNear(
                InvokeGetAnchoredPosition(source, now),
                pausedPosition + TimeSpan.FromMilliseconds(elapsedMs),
                TimeSpan.FromMilliseconds(2),
                $"normal lagging raw report at +{elapsedMs}ms must not pull back the clock");
        }

        // Pause/resume carries the local fractional position, rather than the
        // integer snapshot. Resume immediately continues at exactly 1x.
        var pauseNow = clockStart + ToStopwatchTicks(TimeSpan.FromMilliseconds(8940));
        var beforePause = InvokeGetAnchoredPosition(source, pauseNow);
        ApplySnapshot(source, TimeSpan.FromSeconds(23), wallStart.AddMilliseconds(8900),
            false, true, pauseNow, TimeSpan.FromMilliseconds(40));
        var frozen = InvokeGetAnchoredPosition(source, pauseNow + Stopwatch.Frequency);
        if (frozen != beforePause)
        {
            throw new InvalidOperationException("Pause did not freeze the local fractional position.");
        }

        var resumeNow = pauseNow + 5 * Stopwatch.Frequency;
        ApplySnapshot(source, TimeSpan.FromSeconds(23), wallStart.AddMilliseconds(6800),
            true, true, resumeNow, TimeSpan.FromMilliseconds(5140));
        AssertNear(
            InvokeGetAnchoredPosition(source, resumeNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(1250))),
            beforePause + TimeSpan.FromMilliseconds(1250),
            TimeSpan.FromMilliseconds(2),
            "resume after a pause must retain the fractional anchor and advance immediately");

        VerifyPausedAdjacentIntegerIsIgnored();
        VerifyPausedBoundaryIntegerEchoPreservesFraction();
        VerifyUnconfirmedSmallPausedSeekIsNotAccepted();
        VerifyPausedExternalSeekCanReverse();
        VerifyRepeatedAndOutOfOrderSnapshotsDoNotReanchor();
        VerifyOlderPausedCaptureCannotOverrideNewPlayingSnapshot();
        VerifyLargePlayingSeekUsesDiscontinuityConfirmation();
        VerifyMidTrackAttachRemainsAnEstimate();
    }

    private static void VerifyPausedAdjacentIntegerIsIgnored()
    {
        var observer = new FakePositionObserver { Position = TimeSpan.FromSeconds(16) };
        using var source = new AppleMusicPlaybackSource(observer);
        var start = DateTimeOffset.Parse("2026-11-14T01:00:00Z");
        const long now = 2_000_000_000;
        ApplySnapshot(source, TimeSpan.FromSeconds(15), start, false, true, now, TimeSpan.Zero);
        ApplySnapshot(source, TimeSpan.FromSeconds(16), start.AddMilliseconds(250), false, false,
            now + ToStopwatchTicks(TimeSpan.FromMilliseconds(250)), TimeSpan.Zero);
        if (InvokeGetAnchoredPosition(source, now) != TimeSpan.FromSeconds(15))
        {
            throw new InvalidOperationException("A paused adjacent integer was accepted before 1s.");
        }

        ApplySnapshot(source, TimeSpan.FromSeconds(15), start.AddMilliseconds(500), false, false,
            now + ToStopwatchTicks(TimeSpan.FromMilliseconds(500)), TimeSpan.Zero);
        var settledNow = now + ToStopwatchTicks(TimeSpan.FromMilliseconds(1250));
        ApplySnapshot(source, TimeSpan.FromSeconds(16), start.AddMilliseconds(1250), false, false,
            settledNow, TimeSpan.Zero);
        if (InvokeGetAnchoredPosition(source, settledNow) != TimeSpan.FromSeconds(16))
        {
            throw new InvalidOperationException("A corroborated stable paused seek to 16s was not accepted.");
        }
    }

    private static void VerifyPausedExternalSeekCanReverse()
    {
        var observer = new FakePositionObserver { Position = TimeSpan.FromSeconds(16) };
        using var source = new AppleMusicPlaybackSource(observer);
        var start = DateTimeOffset.Parse("2026-11-14T02:00:00Z");
        const long now = 3_000_000_000;
        ApplySnapshot(source, TimeSpan.FromSeconds(15), start, false, true, now, TimeSpan.Zero);
        ApplySnapshot(source, TimeSpan.FromSeconds(16), start.AddSeconds(1), false, false,
            now + Stopwatch.Frequency, TimeSpan.Zero);
        if (InvokeGetAnchoredPosition(source, now + Stopwatch.Frequency) != TimeSpan.FromSeconds(16))
        {
            throw new InvalidOperationException("Paused seek 15→16 was not recognized.");
        }

        observer.Position = TimeSpan.FromSeconds(15);
        var reverseNow = now + 1100 * Stopwatch.Frequency / 1000;
        ApplySnapshot(source, TimeSpan.FromSeconds(15), start.AddMilliseconds(1100), false, false,
            reverseNow, TimeSpan.Zero);
        if (InvokeGetAnchoredPosition(source, reverseNow) != TimeSpan.FromSeconds(15))
        {
            throw new InvalidOperationException("Paused reverse seek 16→15 was not recognized.");
        }
    }

    private static void VerifyPausedBoundaryIntegerEchoPreservesFraction()
    {
        var observer = new FakePositionObserver { Position = TimeSpan.FromSeconds(16) };
        using var source = new AppleMusicPlaybackSource(observer);
        var start = DateTimeOffset.Parse("2026-11-14T02:30:00Z");
        const long now = 3_500_000_000;
        ApplySnapshot(source, TimeSpan.FromSeconds(14), start, true, true, now, TimeSpan.Zero);
        var pauseNow = now + ToStopwatchTicks(TimeSpan.FromMilliseconds(400));
        ApplySnapshot(source, TimeSpan.FromSeconds(15), start.AddMilliseconds(400), false, true,
            pauseNow, TimeSpan.Zero);
        var earlySnapshotNow = pauseNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(200));
        ApplySnapshot(source, TimeSpan.FromSeconds(16), start.AddMilliseconds(600), false, false,
            earlySnapshotNow, TimeSpan.Zero);
        AssertNear(InvokeGetAnchoredPosition(source, earlySnapshotNow),
            TimeSpan.FromMilliseconds(14400), TimeSpan.FromMilliseconds(2),
            "a paused adjacent integer echo must preserve the playing fraction");
    }

    private static void VerifyUnconfirmedSmallPausedSeekIsNotAccepted()
    {
        var observer = new FakePositionObserver
        {
            CanObserve = false,
            Position = TimeSpan.FromSeconds(16)
        };
        using var source = new AppleMusicPlaybackSource(observer);
        var start = DateTimeOffset.Parse("2026-11-14T02:45:00Z");
        const long now = 3_750_000_000;
        ApplySnapshot(source, TimeSpan.FromSeconds(15), start, false, true, now, TimeSpan.Zero);
        var settledNow = now + Stopwatch.Frequency;
        ApplySnapshot(source, TimeSpan.FromSeconds(16), start.AddSeconds(1), false, false,
            settledNow, TimeSpan.Zero);
        if (InvokeGetAnchoredPosition(source, settledNow) != TimeSpan.FromSeconds(15))
        {
            throw new InvalidOperationException(
                "A stable paused ±1s change without observer confirmation was treated as a seek.");
        }
    }

    private static void VerifyRepeatedAndOutOfOrderSnapshotsDoNotReanchor()
    {
        using var source = new AppleMusicPlaybackSource();
        var start = DateTimeOffset.Parse("2026-11-14T03:00:00Z");
        const long now = 4_000_000_000;
        ApplySnapshot(source, TimeSpan.FromSeconds(30), start, true, true, now, TimeSpan.Zero);
        var at1 = now + Stopwatch.Frequency;
        ApplySnapshot(source, TimeSpan.FromSeconds(31), start.AddSeconds(1), true, false,
            at1, TimeSpan.Zero);
        var at2 = now + 2 * Stopwatch.Frequency;
        ApplySnapshot(source, TimeSpan.FromSeconds(31), start.AddSeconds(2), true, false,
            at2, TimeSpan.Zero);
        AssertNear(InvokeGetAnchoredPosition(source, at2), TimeSpan.FromSeconds(32),
            TimeSpan.FromMilliseconds(2), "fresh repeated raw sample");

        var at3 = now + 3 * Stopwatch.Frequency;
        ApplySnapshot(source, TimeSpan.FromSeconds(29), start.AddMilliseconds(500), true, false,
            at3, TimeSpan.FromMilliseconds(2500));
        AssertNear(InvokeGetAnchoredPosition(source, at3), TimeSpan.FromSeconds(33),
            TimeSpan.FromMilliseconds(2), "out-of-order raw snapshot timestamp");
    }

    private static void VerifyMidTrackAttachRemainsAnEstimate()
    {
        using var source = new AppleMusicPlaybackSource();
        var start = DateTimeOffset.Parse("2026-11-14T04:00:00Z");
        const long now = 5_000_000_000;
        ApplySnapshot(source, TimeSpan.FromSeconds(97), start, true, true, now, TimeSpan.Zero);
        ApplySnapshot(source, TimeSpan.FromSeconds(98), start.AddSeconds(1), true, false,
            now + Stopwatch.Frequency, TimeSpan.Zero);
        AssertNear(InvokeGetAnchoredPosition(source, now + 2 * Stopwatch.Frequency),
            TimeSpan.FromSeconds(99), TimeSpan.FromMilliseconds(2),
            "mid-track attach should extrapolate its reported estimate");
    }

    private static void VerifyLargePlayingSeekUsesDiscontinuityConfirmation()
    {
        var observer = new FakePositionObserver { Position = TimeSpan.FromSeconds(50) };
        using var source = new AppleMusicPlaybackSource(observer);
        var start = DateTimeOffset.Parse("2026-11-14T05:00:00Z");
        const long now = 6_000_000_000;
        ApplySnapshot(source, TimeSpan.FromSeconds(40), start, true, true, now, TimeSpan.Zero);
        var seekNow = now + Stopwatch.Frequency;
        ApplySnapshot(source, TimeSpan.FromSeconds(50), start.AddSeconds(1), true, false,
            seekNow, TimeSpan.Zero);
        AssertNear(InvokeGetAnchoredPosition(source, seekNow), TimeSpan.FromSeconds(50),
            TimeSpan.FromMilliseconds(10),
            "a large playing seek corroborated by the observer must be applied");
    }

    private static void VerifyOlderPausedCaptureCannotOverrideNewPlayingSnapshot()
    {
        using var source = new AppleMusicPlaybackSource();
        var start = DateTimeOffset.Parse("2026-11-14T05:30:00Z");
        const long now = 6_500_000_000;
        ApplySnapshot(source, TimeSpan.FromSeconds(15), start, false, true, now, TimeSpan.Zero);

        var t2 = now + 2 * Stopwatch.Frequency;
        ApplySnapshot(source, TimeSpan.FromSeconds(15), start, true, true, t2,
            TimeSpan.FromSeconds(2));

        // A callback captured at t1 can complete after the newer t2 Playing
        // callback. It must not manufacture a pause edge or reset the anchor.
        var t1 = now + Stopwatch.Frequency;
        ApplySnapshot(source, TimeSpan.FromSeconds(15), start, false, true, t1,
            TimeSpan.FromSeconds(1));

        AssertNear(
            InvokeGetAnchoredPosition(source, t2 + Stopwatch.Frequency),
            TimeSpan.FromSeconds(16),
            TimeSpan.FromMilliseconds(2),
            "older paused capture must not override t2 Playing or stop 1x advancement");
    }

    private static void VerifyPlaybackSourceAudioActivityGate()
    {
        VerifyAudibleResumeEdgeAfterDelayedTimelineSnapshot();
        VerifySilentResumeFallsBackAtObservationDeadline();
        VerifyPauseBeforeAudibleEdgePreservesStatusEdgeElapsedTime();
        VerifyResumeWithoutPriorAudioDoesNotWait();
        VerifyResumeWhileStillAudibleDoesNotWait();
        VerifyUnavailableActivityObserverDoesNotWait();
    }

    private static void VerifyAudibleResumeEdgeAfterDelayedTimelineSnapshot()
    {
        var observer = new FakeActivityObserver();
        const long startNow = 7_000_000_000;
        var startTime = DateTimeOffset.Parse("2026-11-14T06:00:00Z");
        observer.Snapshot = AudibleSnapshot(startNow, startNow);
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        ApplySnapshot(source, TimeSpan.FromSeconds(15), startTime, true, true, startNow, TimeSpan.Zero);

        var pauseNow = startNow + 2 * Stopwatch.Frequency;
        observer.Snapshot = AudibleSnapshot(
            pauseNow - ToStopwatchTicks(TimeSpan.FromMilliseconds(100)), startNow);
        ApplySnapshot(source, TimeSpan.FromSeconds(15), startTime.AddSeconds(2), false, true,
            pauseNow, TimeSpan.Zero);
        var pausedPosition = InvokeGetAnchoredPosition(source, pauseNow);

        var resumeNow = pauseNow + Stopwatch.Frequency;
        observer.Snapshot = SilentSnapshot(
            pauseNow - ToStopwatchTicks(TimeSpan.FromMilliseconds(100)), startNow);
        ApplySnapshot(source, TimeSpan.FromSeconds(15), startTime.AddSeconds(2), true, true,
            resumeNow, TimeSpan.Zero);

        var at100 = resumeNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(100));
        ApplySnapshot(source, TimeSpan.FromSeconds(15), startTime.AddMilliseconds(3100), true, false,
            at100, TimeSpan.Zero);
        AssertNear(InvokeGetAnchoredPosition(source, at100), pausedPosition,
            TimeSpan.FromMilliseconds(2), "fresh same-raw snapshot while waiting for audio edge");

        var onset = resumeNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(200));
        observer.Snapshot = AudibleSnapshot(onset, onset);
        AssertNear(InvokeGetAnchoredPosition(source, onset), pausedPosition,
            TimeSpan.FromMilliseconds(2), "audio-edge timestamp should start local progression");
        var afterOnset = resumeNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(400));
        AssertNear(InvokeGetAnchoredPosition(source, afterOnset),
            pausedPosition + TimeSpan.FromMilliseconds(200),
            TimeSpan.FromMilliseconds(2), "only time after the audible onset should advance");
    }

    private static void VerifySilentResumeFallsBackAtObservationDeadline()
    {
        var observer = new FakeActivityObserver();
        const long startNow = 8_000_000_000;
        var startTime = DateTimeOffset.Parse("2026-11-14T06:10:00Z");
        observer.Snapshot = AudibleSnapshot(startNow, startNow);
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        ApplySnapshot(source, TimeSpan.FromSeconds(20), startTime, true, true, startNow, TimeSpan.Zero);

        var pauseNow = startNow + Stopwatch.Frequency;
        observer.Snapshot = AudibleSnapshot(
            pauseNow - ToStopwatchTicks(TimeSpan.FromMilliseconds(100)), startNow);
        ApplySnapshot(source, TimeSpan.FromSeconds(20), startTime.AddSeconds(1), false, true,
            pauseNow, TimeSpan.Zero);
        var pausedPosition = InvokeGetAnchoredPosition(source, pauseNow);

        var resumeNow = pauseNow + Stopwatch.Frequency;
        observer.Snapshot = SilentSnapshot(
            pauseNow - ToStopwatchTicks(TimeSpan.FromMilliseconds(100)), startNow);
        ApplySnapshot(source, TimeSpan.FromSeconds(20), startTime.AddSeconds(1), true, true,
            resumeNow, TimeSpan.Zero);
        var beforeDeadline = resumeNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(749));
        AssertNear(InvokeGetAnchoredPosition(source, beforeDeadline), pausedPosition,
            TimeSpan.FromMilliseconds(2), "silent resume should remain held before 750ms");
        var deadline = resumeNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(750));
        AssertNear(InvokeGetAnchoredPosition(source, deadline),
            pausedPosition + TimeSpan.FromMilliseconds(750),
            TimeSpan.FromMilliseconds(2), "fallback must include 750ms since Playing edge");
    }

    private static void VerifyResumeWithoutPriorAudioDoesNotWait()
    {
        var observer = new FakeActivityObserver { Snapshot = SilentSnapshot(0, 0) };
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        var wall = DateTimeOffset.Parse("2026-11-14T06:20:00Z");
        const long now = 9_000_000_000;
        ApplySnapshot(source, TimeSpan.FromSeconds(30), wall, false, true, now, TimeSpan.Zero);
        var resume = now + Stopwatch.Frequency;
        ApplySnapshot(source, TimeSpan.FromSeconds(30), wall, true, true, resume, TimeSpan.Zero);
        AssertNear(InvokeGetAnchoredPosition(source,
                resume + ToStopwatchTicks(TimeSpan.FromMilliseconds(200))),
            TimeSpan.FromMilliseconds(30200), TimeSpan.FromMilliseconds(2),
            "initial paused playback without prior audio must not wait");
    }

    private static void VerifyPauseBeforeAudibleEdgePreservesStatusEdgeElapsedTime()
    {
        var observer = new FakeActivityObserver();
        const long startNow = 8_500_000_000;
        var wall = DateTimeOffset.Parse("2026-11-14T06:15:00Z");
        observer.Snapshot = AudibleSnapshot(startNow, startNow);
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        ApplySnapshot(source, TimeSpan.FromSeconds(25), wall, true, true,
            startNow, TimeSpan.Zero);

        var pauseNow = startNow + Stopwatch.Frequency;
        observer.Snapshot = AudibleSnapshot(
            pauseNow - ToStopwatchTicks(TimeSpan.FromMilliseconds(100)), startNow);
        ApplySnapshot(source, TimeSpan.FromSeconds(25), wall.AddSeconds(1), false, true,
            pauseNow, TimeSpan.Zero);
        var pausedPosition = InvokeGetAnchoredPosition(source, pauseNow);

        var resumeNow = pauseNow + Stopwatch.Frequency;
        observer.Snapshot = SilentSnapshot(
            pauseNow - ToStopwatchTicks(TimeSpan.FromMilliseconds(100)), startNow);
        ApplySnapshot(source, TimeSpan.FromSeconds(25), wall.AddSeconds(1), true, true,
            resumeNow, TimeSpan.Zero);

        var quickPause = resumeNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(300));
        ApplySnapshot(source, TimeSpan.FromSeconds(25), wall.AddMilliseconds(1300), false, true,
            quickPause, TimeSpan.Zero);
        AssertNear(InvokeGetAnchoredPosition(source, quickPause),
            pausedPosition + TimeSpan.FromMilliseconds(300),
            TimeSpan.FromMilliseconds(2),
            "pausing before a new audio edge must preserve elapsed status-edge time");
        AssertNear(InvokeGetAnchoredPosition(source,
                quickPause + ToStopwatchTicks(TimeSpan.FromMilliseconds(200))),
            pausedPosition + TimeSpan.FromMilliseconds(300),
            TimeSpan.FromMilliseconds(2),
            "quick pause must freeze the preserved 300ms progression");
    }

    private static void VerifyResumeWhileStillAudibleDoesNotWait()
    {
        var observer = new FakeActivityObserver();
        var wall = DateTimeOffset.Parse("2026-11-14T06:30:00Z");
        const long now = 10_000_000_000;
        observer.Snapshot = AudibleSnapshot(now, now);
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        ApplySnapshot(source, TimeSpan.FromSeconds(40), wall, true, true, now, TimeSpan.Zero);
        var pauseNow = now + Stopwatch.Frequency;
        observer.Snapshot = AudibleSnapshot(pauseNow, now);
        ApplySnapshot(source, TimeSpan.FromSeconds(40), wall.AddSeconds(1), false, true,
            pauseNow, TimeSpan.Zero);
        var resume = pauseNow + Stopwatch.Frequency;
        observer.Snapshot = AudibleSnapshot(resume, now);
        ApplySnapshot(source, TimeSpan.FromSeconds(40), wall.AddSeconds(1), true, true,
            resume, TimeSpan.Zero);
        AssertNear(InvokeGetAnchoredPosition(source,
                resume + ToStopwatchTicks(TimeSpan.FromMilliseconds(200))),
            TimeSpan.FromMilliseconds(41200), TimeSpan.FromMilliseconds(2),
            "resuming while still audible must progress immediately");
    }

    private static void VerifyUnavailableActivityObserverDoesNotWait()
    {
        var observer = new FakeActivityObserver();
        var wall = DateTimeOffset.Parse("2026-11-14T06:40:00Z");
        const long now = 11_000_000_000;
        observer.Snapshot = AudibleSnapshot(now, now);
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        ApplySnapshot(source, TimeSpan.FromSeconds(50), wall, true, true, now, TimeSpan.Zero);
        var pauseNow = now + Stopwatch.Frequency;
        observer.Snapshot = AudibleSnapshot(pauseNow, now);
        ApplySnapshot(source, TimeSpan.FromSeconds(50), wall.AddSeconds(1), false, true,
            pauseNow, TimeSpan.Zero);
        var resume = pauseNow + Stopwatch.Frequency;
        observer.Snapshot = default;
        ApplySnapshot(source, TimeSpan.FromSeconds(50), wall.AddSeconds(1), true, true,
            resume, TimeSpan.Zero);
        AssertNear(InvokeGetAnchoredPosition(source,
                resume + ToStopwatchTicks(TimeSpan.FromMilliseconds(200))),
            TimeSpan.FromMilliseconds(51200), TimeSpan.FromMilliseconds(2),
            "unavailable activity observer must fall back to Playing-edge progression");
    }

    private static PlaybackActivitySnapshot AudibleSnapshot(long lastAudible, long started) =>
        new(true, true, lastAudible, started, IsActive: true, LastActiveStartedTimestamp: started);

    private static PlaybackActivitySnapshot SilentSnapshot(long lastAudible, long started) =>
        new(true, false, lastAudible, started);

    private static PlaybackActivitySnapshot ActiveSnapshot(long started) =>
        new(true, false, 0, 0, IsActive: true, LastActiveStartedTimestamp: started);

    private static PlaybackActivitySnapshot InactiveSnapshot() =>
        new(true, false, 0, 0);

    private sealed class FakeActivityObserver : IPlaybackActivityObserver
    {
        public PlaybackActivitySnapshot Snapshot { get; set; }

        public PlaybackActivitySnapshot GetSnapshot() => Snapshot;
    }

    private static void VerifyTrackRebaseSnapshotGuards()
    {
        VerifyOlderTrackRebaseCannotApplyPositionTen();
        VerifyOlderCaptureCannotOverridePause();
        VerifyFreshTrackRebaseSucceeds();
    }

    private static void VerifyOlderTrackRebaseCannotApplyPositionTen()
    {
        using var source = new AppleMusicPlaybackSource();
        var timeline = DateTimeOffset.Parse("2026-11-14T07:00:00Z");
        const long now = 12_000_000_000;
        ApplySnapshot(source, TimeSpan.Zero, timeline, false, true, now, TimeSpan.Zero);

        // New track raw=0 is accepted; a later-completing metadata/UIA read from
        // the old track proposes position 10 but carries an older timeline stamp.
        InvokeApplyTrackRebaseSnapshot(
            source,
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(10),
            timeline.AddSeconds(-1),
            isPlaying: false,
            now + ToStopwatchTicks(TimeSpan.FromMilliseconds(100)),
            observedPositionMilliseconds: 10_000,
            capturedAt: now + ToStopwatchTicks(TimeSpan.FromMilliseconds(100)));

        if (InvokeGetAnchoredPosition(source, now) != TimeSpan.Zero)
        {
            throw new InvalidOperationException(
                "An older track-rebase snapshot applied its stale position 10 instead of preserving raw 0.");
        }
    }

    private static void VerifyOlderCaptureCannotOverridePause()
    {
        using var source = new AppleMusicPlaybackSource();
        var timeline = DateTimeOffset.Parse("2026-11-14T07:10:00Z");
        const long pausedAt = 13_000_000_000;
        ApplySnapshot(source, TimeSpan.FromSeconds(4), timeline.AddSeconds(2), false, true,
            pausedAt, TimeSpan.Zero);

        // Timeline metadata can look new/equal while the captured playing state
        // itself is older than the already accepted pause.
        InvokeApplyTrackRebaseSnapshot(
            source,
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(10),
            timeline.AddSeconds(3),
            isPlaying: true,
            pausedAt - Stopwatch.Frequency / 10,
            observedPositionMilliseconds: 10_000,
            capturedAt: pausedAt - Stopwatch.Frequency / 10);

        if (InvokeGetAnchoredPosition(source, pausedAt + Stopwatch.Frequency) != TimeSpan.FromSeconds(4))
        {
            throw new InvalidOperationException(
                "An older captured Playing state overrode the already accepted pause.");
        }
    }

    private static void VerifyFreshTrackRebaseSucceeds()
    {
        using var source = new AppleMusicPlaybackSource();
        var timeline = DateTimeOffset.Parse("2026-11-14T07:20:00Z");
        const long now = 14_000_000_000;
        ApplySnapshot(source, TimeSpan.FromSeconds(50), timeline, false, true, now, TimeSpan.Zero);
        var rebaseNow = now + Stopwatch.Frequency;
        InvokeApplyTrackRebaseSnapshot(
            source,
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            timeline.AddSeconds(1),
            isPlaying: true,
            rebaseNow,
            observedPositionMilliseconds: 5_000,
            capturedAt: rebaseNow);

        AssertNear(InvokeGetAnchoredPosition(source, rebaseNow + Stopwatch.Frequency),
            TimeSpan.FromSeconds(6), TimeSpan.FromMilliseconds(2),
            "fresh track-rebase snapshot should establish its new anchor");
    }

    private static void VerifyTrackAudioObservationBoundaries()
    {
        VerifyTrackAudioOnsetStartsAtPositionZero();
        VerifyRawOneBeforeOnsetIsUsedAtAudioEdge();
        VerifyTransientPreflightActiveDoesNotResolveTrackGate();
        VerifyFractionalTrackGateConfirmationIsMonotonic();
        VerifyPlayingAfterPausedTrackRebaseArmsStartupGate();
        VerifyQuickPauseRestoresFractionalTrackGateFallback();
        VerifyOldTrackActiveDoesNotResolveQuickNewTrackGate();
        VerifyPausedIntegerEchoCannotSetTrackAudioFloor();
        VerifyTrackAudioSilenceTimeoutPreservesElapsedTime();
        VerifyUnavailableObserverDoesNotHoldNewTrack();
    }

    private static void VerifyTrackAudioOnsetStartsAtPositionZero()
    {
        var observer = new FakeActivityObserver { Snapshot = SilentSnapshot(0, 0) };
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        var wall = DateTimeOffset.Parse("2026-11-14T08:00:00Z");
        const long startNow = 15_000_000_000;
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.Zero, TimeSpan.Zero, wall, true, startNow, 0, startNow);

        var onset = startNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(650));
        observer.Snapshot = ActiveSnapshot(onset);
        AssertNear(InvokeGetAnchoredPosition(source, onset), TimeSpan.Zero,
            TimeSpan.FromMilliseconds(2), "new-track clock should remain held until Active is stable");
        AssertNear(InvokeGetAnchoredPosition(source,
                onset + ToStopwatchTicks(TimeSpan.FromMilliseconds(100))),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(2),
            "stable Active should backdate the anchor to its onset");
        AssertNear(InvokeGetAnchoredPosition(source,
                startNow + Stopwatch.Frequency),
            TimeSpan.FromMilliseconds(350), TimeSpan.FromMilliseconds(2),
            "new-track time should advance from the audible onset");
    }

    private static void VerifyRawOneBeforeOnsetIsUsedAtAudioEdge()
    {
        var observer = new FakeActivityObserver { Snapshot = SilentSnapshot(0, 0) };
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        var wall = DateTimeOffset.Parse("2026-11-14T08:10:00Z");
        const long startNow = 16_000_000_000;
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.Zero, TimeSpan.Zero, wall, true, startNow, 0, startNow);

        var reportNow = startNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(400));
        ApplySnapshot(source, TimeSpan.FromSeconds(1), wall.AddMilliseconds(397),
            true, false, reportNow, TimeSpan.FromMilliseconds(3));
        AssertNear(InvokeGetAnchoredPosition(source, reportNow), TimeSpan.Zero,
            TimeSpan.FromMilliseconds(2), "raw=1 report before sound must remain held");

        var onset = startNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(650));
        observer.Snapshot = ActiveSnapshot(onset);
        AssertNear(InvokeGetAnchoredPosition(source, onset), TimeSpan.Zero,
            TimeSpan.FromMilliseconds(2), "startup raw=1 must not override the audio-edge anchor");
        AssertNear(InvokeGetAnchoredPosition(source,
                onset + ToStopwatchTicks(TimeSpan.FromMilliseconds(100))),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(2),
            "stable Active should resolve from its onset, not add the stability delay");
        AssertNear(InvokeGetAnchoredPosition(source,
                startNow + Stopwatch.Frequency),
            TimeSpan.FromMilliseconds(350), TimeSpan.FromMilliseconds(2),
            "after onset the local clock should add only post-onset elapsed time");
    }

    private static void VerifyTransientPreflightActiveDoesNotResolveTrackGate()
    {
        var observer = new FakeActivityObserver { Snapshot = InactiveSnapshot() };
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        var wall = DateTimeOffset.Parse("2026-11-14T08:15:00Z");
        const long startNow = 16_500_000_000;
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.Zero, TimeSpan.Zero, wall, true, startNow, 0, startNow);

        var preflightActive = startNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(200));
        observer.Snapshot = ActiveSnapshot(preflightActive);
        AssertNear(InvokeGetAnchoredPosition(source, preflightActive), TimeSpan.Zero,
            TimeSpan.FromMilliseconds(2), "brief preflight Active should not advance startup clock");

        var preflightInactive = preflightActive + ToStopwatchTicks(TimeSpan.FromMilliseconds(16));
        observer.Snapshot = InactiveSnapshot();
        AssertNear(InvokeGetAnchoredPosition(source, preflightInactive), TimeSpan.Zero,
            TimeSpan.FromMilliseconds(2), "preflight Active that becomes Inactive is not the track edge");

        var realActive = startNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(650));
        observer.Snapshot = ActiveSnapshot(realActive);
        AssertNear(InvokeGetAnchoredPosition(source,
                realActive + ToStopwatchTicks(TimeSpan.FromMilliseconds(100))),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(2),
            "stable track Active should backdate to the real onset after transient preflight");
    }

    private static void VerifyFractionalTrackGateConfirmationIsMonotonic()
    {
        var observer = new FakeActivityObserver { Snapshot = InactiveSnapshot() };
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        var wall = DateTimeOffset.Parse("2026-11-14T08:17:00Z");
        const long startNow = 16_700_000_000;
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.FromMilliseconds(600), TimeSpan.Zero, wall,
            true, startNow, 0, startNow);

        var publishedPosition = InvokeGetAnchoredPosition(source, startNow);
        AssertNear(publishedPosition, TimeSpan.Zero, TimeSpan.FromMilliseconds(2),
            "confirmed new-track startup gate should publish its temporary zero anchor");

        var onset = startNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(250));
        observer.Snapshot = ActiveSnapshot(onset);
        var afterStableActive = onset + ToStopwatchTicks(TimeSpan.FromMilliseconds(100));
        var confirmedPosition = InvokeGetAnchoredPosition(source, afterStableActive);
        if (confirmedPosition < publishedPosition)
        {
            throw new InvalidOperationException(
                $"Track Active confirmation moved the published position backwards: " +
                $"{publishedPosition.TotalMilliseconds:F3}ms -> {confirmedPosition.TotalMilliseconds:F3}ms.");
        }
        AssertNear(confirmedPosition, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(2),
            "fractional fallback must not reappear when the confirmed startup anchor resolves");
    }

    private static void VerifyQuickPauseRestoresFractionalTrackGateFallback()
    {
        var observer = new FakeActivityObserver { Snapshot = InactiveSnapshot() };
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        var wall = DateTimeOffset.Parse("2026-11-14T08:18:00Z");
        const long startNow = 16_800_000_000;
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.FromMilliseconds(600), TimeSpan.Zero, wall,
            true, startNow, 0, startNow);

        var pauseNow = startNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(300));
        ApplySnapshot(source, TimeSpan.Zero, wall.AddMilliseconds(300), false, true,
            pauseNow, TimeSpan.Zero);
        AssertNear(InvokeGetAnchoredPosition(source, pauseNow),
            TimeSpan.FromMilliseconds(900), TimeSpan.FromMilliseconds(2),
            "quick pause should restore fractional fallback plus elapsed playing time");
        AssertNear(InvokeGetAnchoredPosition(source,
                pauseNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(200))),
            TimeSpan.FromMilliseconds(900), TimeSpan.FromMilliseconds(2),
            "after quick pause the restored fallback position should remain frozen");
    }

    private static void VerifyPlayingAfterPausedTrackRebaseArmsStartupGate()
    {
        var observer = new FakeActivityObserver { Snapshot = InactiveSnapshot() };
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        var wall = DateTimeOffset.Parse("2026-11-14T08:19:00Z");
        const long rebaseNow = 16_900_000_000;
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.Zero, TimeSpan.Zero, wall,
            false, rebaseNow, 0, rebaseNow);

        var playingNow = rebaseNow + Stopwatch.Frequency;
        ApplySnapshot(source, TimeSpan.Zero, wall.AddSeconds(1), true, true,
            playingNow, TimeSpan.Zero);
        AssertNear(InvokeGetAnchoredPosition(source,
                playingNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(200))),
            TimeSpan.Zero, TimeSpan.FromMilliseconds(2),
            "Playing after a paused metadata rebase should arm the startup audio gate");

        var onset = playingNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(400));
        observer.Snapshot = ActiveSnapshot(onset);
        AssertNear(InvokeGetAnchoredPosition(source,
                onset + ToStopwatchTicks(TimeSpan.FromMilliseconds(100))),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(2),
            "post-Playing Active should resolve the one-time startup gate from its onset");
    }

    private static void VerifyOldTrackActiveDoesNotResolveQuickNewTrackGate()
    {
        var observer = new FakeActivityObserver { Snapshot = InactiveSnapshot() };
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        var wall = DateTimeOffset.Parse("2026-11-14T08:19:30Z");
        const long pausedRebaseNow = 19_500_000_000;
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.Zero, TimeSpan.Zero, wall,
            false, pausedRebaseNow, 0, pausedRebaseNow);

        var playingNow = pausedRebaseNow + Stopwatch.Frequency;
        ApplySnapshot(source, TimeSpan.Zero, wall.AddSeconds(1), true, true,
            playingNow, TimeSpan.Zero);

        // The old track's audio becomes Active after resume and satisfies that
        // track's startup observation before the next confirmed metadata change.
        var oldTrackOnset = playingNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(200));
        observer.Snapshot = ActiveSnapshot(oldTrackOnset);
        AssertNear(InvokeGetAnchoredPosition(source,
                oldTrackOnset + ToStopwatchTicks(TimeSpan.FromMilliseconds(100))),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(2),
            "old track Active onset should resolve only the old track startup gate");

        var newTrackNow = playingNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(400));
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.FromMilliseconds(600), TimeSpan.Zero, wall.AddMilliseconds(1400),
            true, newTrackNow, 0, newTrackNow);
        AssertNear(InvokeGetAnchoredPosition(source, newTrackNow), TimeSpan.FromMilliseconds(600),
            TimeSpan.FromMilliseconds(2),
            "quick confirmed new track should use fallback when only an old Active edge exists");

        var beforeFallback = newTrackNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(200));
        AssertNear(InvokeGetAnchoredPosition(source, beforeFallback), TimeSpan.FromMilliseconds(800),
            TimeSpan.FromMilliseconds(2),
            "the old track Active timestamp must not reset the new track clock");

        var afterFallback = newTrackNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(3200));
        AssertNear(InvokeGetAnchoredPosition(source, afterFallback),
            TimeSpan.FromMilliseconds(3800), TimeSpan.FromMilliseconds(2),
            "without a new Active edge the new track should keep advancing from its fallback");
    }

    private static void VerifyPausedIntegerEchoCannotSetTrackAudioFloor()
    {
        var observer = new FakeActivityObserver { Snapshot = InactiveSnapshot() };
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        var wall = DateTimeOffset.Parse("2026-11-14T08:21:00Z");
        const long trackStart = 19_800_000_000;
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), wall,
            false, trackStart, 1000, trackStart);

        var integerEchoNow = trackStart + ToStopwatchTicks(TimeSpan.FromMilliseconds(100));
        ApplySnapshot(source, TimeSpan.Zero, wall.AddMilliseconds(100), false, false,
            integerEchoNow, TimeSpan.Zero);
        AssertNear(InvokeGetAnchoredPosition(source, integerEchoNow), TimeSpan.FromSeconds(1),
            TimeSpan.FromMilliseconds(2),
            "paused adjacent raw=0 echo must not replace the established position");

        var oldActiveOnset = trackStart + ToStopwatchTicks(TimeSpan.FromMilliseconds(200));
        observer.Snapshot = ActiveSnapshot(oldActiveOnset);
        var newTrackNow = trackStart + ToStopwatchTicks(TimeSpan.FromMilliseconds(300));
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.FromMilliseconds(600), TimeSpan.Zero, wall.AddMilliseconds(300),
            true, newTrackNow, 0, newTrackNow);

        AssertNear(InvokeGetAnchoredPosition(source, newTrackNow), TimeSpan.FromMilliseconds(600),
            TimeSpan.FromMilliseconds(2),
            "ignored paused raw=1→0 echo must not lower the Active floor for a new track");
        AssertNear(InvokeGetAnchoredPosition(source,
                newTrackNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(200))),
            TimeSpan.FromMilliseconds(800), TimeSpan.FromMilliseconds(2),
            "stale Active after an ignored integer echo must not rebase the new track clock");
    }

    private static void VerifyTrackAudioSilenceTimeoutPreservesElapsedTime()
    {
        var observer = new FakeActivityObserver { Snapshot = SilentSnapshot(0, 0) };
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        var wall = DateTimeOffset.Parse("2026-11-14T08:20:00Z");
        const long startNow = 17_000_000_000;
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.Zero, TimeSpan.Zero, wall, true, startNow, 0, startNow);

        var justBeforeTimeout = startNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(3099));
        AssertNear(InvokeGetAnchoredPosition(source, justBeforeTimeout), TimeSpan.Zero,
            TimeSpan.FromMilliseconds(2), "new-track audio wait should hold before its 3.1-second deadline");
        var afterTimeout = startNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(3200));
        AssertNear(InvokeGetAnchoredPosition(source, afterTimeout),
            TimeSpan.FromMilliseconds(3200), TimeSpan.FromMilliseconds(2),
            "silence timeout should fall back to the original status edge without dropping elapsed time");
    }

    private static void VerifyUnavailableObserverDoesNotHoldNewTrack()
    {
        using var source = new AppleMusicPlaybackSource();
        var wall = DateTimeOffset.Parse("2026-11-14T08:30:00Z");
        const long startNow = 18_000_000_000;
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.Zero, TimeSpan.Zero, wall, true, startNow, 0, startNow);

        var after650 = startNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(650));
        AssertNear(InvokeGetAnchoredPosition(source, after650),
            TimeSpan.FromMilliseconds(650), TimeSpan.FromMilliseconds(2),
            "missing activity observer should not hold new-track progression");
    }

    private static void VerifyTrackRebaseCancelsOldAudioGates()
    {
        VerifyTrackRebaseCancelsOldResumeGate();
        VerifyOldTrackAudioEdgeCannotResolveNewTrackGate();
    }

    private static void VerifyTrackRebaseCancelsOldResumeGate()
    {
        var observer = new FakeActivityObserver();
        var wall = DateTimeOffset.Parse("2026-11-14T08:40:00Z");
        const long startNow = 19_000_000_000;
        observer.Snapshot = AudibleSnapshot(startNow, startNow);
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15), wall,
            true, startNow, 15_000, startNow);

        var pauseNow = startNow + Stopwatch.Frequency;
        observer.Snapshot = AudibleSnapshot(
            pauseNow - ToStopwatchTicks(TimeSpan.FromMilliseconds(100)), startNow);
        ApplySnapshot(source, TimeSpan.FromSeconds(15), wall.AddSeconds(1), false, true,
            pauseNow, TimeSpan.Zero);
        var resumeNow = pauseNow + Stopwatch.Frequency;
        observer.Snapshot = SilentSnapshot(
            pauseNow - ToStopwatchTicks(TimeSpan.FromMilliseconds(100)), startNow);
        ApplySnapshot(source, TimeSpan.FromSeconds(15), wall.AddSeconds(1), true, true,
            resumeNow, TimeSpan.Zero);
        if (!GetPrivateField<bool>(source, "_waitingForResumeAudio"))
        {
            throw new InvalidOperationException("Fixture did not arm the old resume-audio gate.");
        }

        var trackChangeNow = resumeNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(300));
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.Zero, TimeSpan.Zero, wall.AddMilliseconds(1300),
            true, trackChangeNow, 0, trackChangeNow);
        if (GetPrivateField<bool>(source, "_waitingForResumeAudio")
            || !GetPrivateField<bool>(source, "_waitingForTrackAudio"))
        {
            throw new InvalidOperationException(
                "A new-track rebase did not cancel the previous resume gate before arming track-audio observation.");
        }

        var afterOldResumeDeadline = trackChangeNow
            + ToStopwatchTicks(TimeSpan.FromMilliseconds(600));
        AssertNear(InvokeGetAnchoredPosition(source, afterOldResumeDeadline), TimeSpan.Zero,
            TimeSpan.FromMilliseconds(2),
            "the old resume timeout must not apply a second fallback to the new-track anchor");
    }

    private static void VerifyOldTrackAudioEdgeCannotResolveNewTrackGate()
    {
        var observer = new FakeActivityObserver { Snapshot = SilentSnapshot(0, 0) };
        using var source = new AppleMusicPlaybackSource(activityObserver: observer);
        var wall = DateTimeOffset.Parse("2026-11-14T08:50:00Z");
        const long startNow = 20_000_000_000;
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.Zero, TimeSpan.Zero, wall, true, startNow, 0, startNow);

        // The old track reports raw=1 while still silent, then an onset is observed
        // shortly before a new raw-zero track is rebased.
        var rawOneNow = startNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(100));
        ApplySnapshot(source, TimeSpan.FromSeconds(1), wall.AddMilliseconds(97),
            true, false, rawOneNow, TimeSpan.FromMilliseconds(3));
        var oldOnset = startNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(300));
        observer.Snapshot = SilentSnapshot(oldOnset, oldOnset);
        var newTrackNow = startNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(400));
        InvokeApplyTrackRebaseSnapshot(
            source, TimeSpan.Zero, TimeSpan.Zero, wall.AddMilliseconds(400),
            true, newTrackNow, 0, newTrackNow);

        if (!GetPrivateField<bool>(source, "_waitingForTrackAudio")
            || GetPrivateField<string>(source, "_anchorOrigin") != "reported-estimate")
        {
            throw new InvalidOperationException(
                "Arming the new-track audio gate resolved or mutated the old track's audio gate.");
        }

        AssertNear(InvokeGetAnchoredPosition(source,
                newTrackNow + ToStopwatchTicks(TimeSpan.FromMilliseconds(100))),
            TimeSpan.Zero, TimeSpan.FromMilliseconds(2),
            "an old-track audio onset must not resolve the newly armed track gate");
    }

    // Real steady publications (LastUpdatedTime offsets and whole seconds) from
    // recorded sessions, with the local clock's origin at that time and the
    // native-lyrics/overlay offset measured from the same-screen video.
    private static readonly RecordedPublicationSegment[] RecordedPublicationSegments =
    [
        new("track-audio-edge-20261114 resume",
            [0, 1031, 1903, 2933, 3962, 4981, 6010, 7041, 8101, 9099, 10129, 11158, 12288, 13216,
             14242, 15259, 16291, 17320, 18351, 19381, 20409, 21439, 22467, 23494, 24512, 25543,
             26573, 27603, 28787, 29704],
            [66, 67, 68, 69, 70, 71, 72, 73, 74, 75, 76, 77, 78, 79, 80, 81, 82, 83, 84, 86, 87, 88,
             89, 90, 91, 92, 93, 94, 95, 96],
            -67524.1, -80),
        new("final-stream-start-20261114 resume",
            [0, 1201, 1907, 2935, 3964, 4995, 6024, 7055, 8148, 9104, 10134, 11163, 12191, 13208,
             14238, 15270, 16290, 17320, 18350, 19381, 20410, 21441, 22472, 23497, 24662, 25552],
            [29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 45, 46, 47, 48, 49, 50, 51,
             52, 53, 54, 55],
            -30970.4, 280),
        new("track-bootstrap-20261114 track start",
            [0, 946, 1977, 2995, 4025, 5041, 6110, 7102, 8197, 9218, 10319, 11211, 12319, 13357,
             14282, 15312, 16342, 17371, 18400, 19625, 20456, 21485, 22515, 23544, 24574, 25781,
             26651, 27664, 28679, 29708, 30737, 31765, 32798, 33827],
            [2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 25, 26,
             27, 28, 29, 30, 31, 32, 33, 34, 35, 36],
            -2110.8, -1347)
    ];

    private static object[] VerifyRecordedPublicationPhase()
    {
        const long start = 90_000_000_000;
        var results = new List<object>();
        foreach (var segment in RecordedPublicationSegments)
        {
            var tracker = new PublishedPositionPhaseTracker();
            for (var index = 0; index < segment.PublicationOffsetsMilliseconds.Length; index++)
            {
                tracker.Observe(
                    start + ToStopwatchTicks(TimeSpan.FromMilliseconds(segment.PublicationOffsetsMilliseconds[index])),
                    TimeSpan.FromSeconds(segment.RawSeconds[index]));
            }

            if (!tracker.TryGetEstimate(out var estimate) || estimate.TightOrigin is not { } tight)
            {
                throw new InvalidOperationException(
                    $"{segment.Name}: no skip-based phase estimate from recorded publications.");
            }

            var localOrigin = start + ToStopwatchTicks(
                TimeSpan.FromMilliseconds(segment.LocalOriginMilliseconds));
            var estimatedError = (tight - localOrigin) * 1000.0 / Stopwatch.Frequency;
            if (Math.Abs(estimatedError - segment.VisualErrorMilliseconds) > 60)
            {
                throw new InvalidOperationException(
                    $"{segment.Name}: estimated clock error {estimatedError:F0}ms, " +
                    $"video showed {segment.VisualErrorMilliseconds}ms.");
            }

            if (estimate.LowerOrigin is { } lower && (tight < lower || tight > estimate.UpperOrigin))
            {
                throw new InvalidOperationException($"{segment.Name}: estimate outside its bounds.");
            }

            results.Add(new
            {
                segment.Name,
                estimatedErrorMilliseconds = Math.Round(estimatedError, 1),
                videoErrorMilliseconds = segment.VisualErrorMilliseconds
            });
        }

        return [.. results];
    }

    /// <summary>
    /// End-to-end through ApplyTimelineSnapshot with a synthetic Apple Music
    /// publisher: a 1.029 s timer with jitter and occasional late deliveries,
    /// publishing floor(progress one second earlier).
    /// </summary>
    private static object VerifyPublishedPhaseCorrection(
        string name,
        TimeSpan? initialError,
        double initialPhaseSeconds)
    {
        using var source = new AppleMusicPlaybackSource();
        var wall = DateTimeOffset.Parse("2026-12-17T00:00:00Z");
        const long start = 100_000_000_000;
        var truthAtStart = TimeSpan.FromSeconds(40 + initialPhaseSeconds + 1);
        var origin = start - ToStopwatchTicks(truthAtStart);
        TimeSpan Truth(long timestamp) =>
            TimeSpan.FromSeconds((timestamp - origin) / (double)Stopwatch.Frequency);

        var period = TimeSpan.FromMilliseconds(1029);
        var deliveryAge = TimeSpan.FromMilliseconds(3);
        long ReportTime(int index) =>
            start + ToStopwatchTicks(period * index
                + TimeSpan.FromMilliseconds((index * 37 % 21) - 10));
        TimeSpan ReportDelay(int index) =>
            index % 13 == 7 ? TimeSpan.FromMilliseconds(120) : TimeSpan.Zero;

        void Publish(int index, bool force)
        {
            var sampled = ReportTime(index);
            var raw = TimeSpan.FromSeconds(Math.Floor((Truth(sampled)
                - PublishedPositionPhaseTracker.PublicationLag).TotalSeconds));
            var published = sampled + ToStopwatchTicks(ReportDelay(index));
            var received = published + ToStopwatchTicks(deliveryAge);
            ApplySnapshot(source, raw,
                wall + Stopwatch.GetElapsedTime(start, published), true, force,
                received, deliveryAge);
        }

        Publish(0, true);
        var firstReceipt = ReportTime(0) + ToStopwatchTicks(deliveryAge);
        if (initialError is { } error)
        {
            SetPrivateField(source, "_positionAnchor", Truth(firstReceipt) + error);
            SetPrivateField(source, "_positionAnchorTimestamp", firstReceipt);
        }

        var initial = InvokeGetAnchoredPosition(source, firstReceipt) - Truth(firstReceipt);
        var checkMonotonic = initial.Duration() < TimeSpan.FromMilliseconds(600);
        var previousTime = firstReceipt;
        var previousPosition = InvokeGetAnchoredPosition(source, firstReceipt);
        TimeSpan? convergedAfter = null;
        var finalError = TimeSpan.Zero;
        for (var index = 1; index <= 75; index++)
        {
            Publish(index, false);
            var received = ReportTime(index) + ToStopwatchTicks(ReportDelay(index) + deliveryAge);
            foreach (var probe in new[] { received, received + ToStopwatchTicks(TimeSpan.FromMilliseconds(500)) })
            {
                var position = InvokeGetAnchoredPosition(source, probe);
                var elapsed = Stopwatch.GetElapsedTime(previousTime, probe);
                if (checkMonotonic && elapsed > TimeSpan.Zero)
                {
                    var rate = (position - previousPosition).TotalSeconds / elapsed.TotalSeconds;
                    if (rate < 0.895 || rate > 1.105)
                    {
                        throw new InvalidOperationException(
                            $"{name}: clock rate {rate:F3} outside the bounded slew at report {index}.");
                    }
                }

                previousTime = probe;
                previousPosition = position;
                finalError = position - Truth(probe);
            }

            if (finalError.Duration() <= TimeSpan.FromMilliseconds(40))
            {
                convergedAfter ??= Stopwatch.GetElapsedTime(start, received);
            }
            else
            {
                convergedAfter = null;
            }
        }

        if (finalError.Duration() > TimeSpan.FromMilliseconds(40) || convergedAfter is null)
        {
            throw new InvalidOperationException(
                $"{name}: final clock error {finalError.TotalMilliseconds:F1}ms after 77s.");
        }

        return new
        {
            name,
            initialErrorMilliseconds = Math.Round(initial.TotalMilliseconds, 1),
            withinFortyMillisecondsAfterSeconds = Math.Round(convergedAfter.Value.TotalSeconds, 1),
            finalErrorMilliseconds = Math.Round(finalError.TotalMilliseconds, 1)
        };
    }

    private static void VerifyPublishedPhaseIgnoresStartupPublications()
    {
        // Recorded resume shape: two fresher publications, a ~2 s gap, then the
        // steady timer. The fresher ones must not become bounds.
        var tracker = new PublishedPositionPhaseTracker();
        const long start = 110_000_000_000;
        var offsets = new[] { 969, 1921, 3873, 4885, 5914 };
        var raws = new[] { 17, 18, 19, 20, 21 };
        for (var index = 0; index < offsets.Length; index++)
        {
            tracker.Observe(start + ToStopwatchTicks(TimeSpan.FromMilliseconds(offsets[index])),
                TimeSpan.FromSeconds(raws[index]));
        }

        if (!tracker.TryGetEstimate(out var estimate) || estimate.SampleCount != 1)
        {
            throw new InvalidOperationException(
                "Only the 20-second report is both preceded and followed by a timer tick.");
        }

        var expectedBound = start + ToStopwatchTicks(TimeSpan.FromMilliseconds(4885)
            - TimeSpan.FromSeconds(20) - PublishedPositionPhaseTracker.PublicationLag);
        if (estimate.UpperOrigin != expectedBound || estimate.TightOrigin is not null)
        {
            throw new InvalidOperationException("A startup publication was used as a phase bound.");
        }
    }

    private static void VerifyPublishedPhaseStallDropsOldBounds()
    {
        var tracker = new PublishedPositionPhaseTracker();
        const long start = 120_000_000_000;
        var interval = ToStopwatchTicks(TimeSpan.FromMilliseconds(1029));
        for (var index = 0; index < 10; index++)
        {
            tracker.Observe(start + index * interval, TimeSpan.FromSeconds(30 + index));
        }

        // Progress stalls for two seconds (repeated integers are ignored), then
        // resumes one second behind wall time.
        var resumed = start + 9 * interval + ToStopwatchTicks(TimeSpan.FromSeconds(3));
        tracker.Observe(start + 9 * interval + ToStopwatchTicks(TimeSpan.FromSeconds(1)),
            TimeSpan.FromSeconds(39));
        tracker.Observe(resumed, TimeSpan.FromSeconds(40));
        if (tracker.SampleCount != 0)
        {
            throw new InvalidOperationException("A stall did not discard the earlier phase bounds.");
        }

        for (var index = 1; index <= 4; index++)
        {
            tracker.Observe(resumed + index * interval, TimeSpan.FromSeconds(40 + index));
        }

        if (!tracker.TryGetEstimate(out var estimate)
            || estimate.UpperOrigin < start + ToStopwatchTicks(TimeSpan.FromSeconds(-30 + 1)))
        {
            throw new InvalidOperationException("Bounds after a stall still describe the old origin.");
        }
    }

    private static void VerifyPublishedPhaseResetsOnPause()
    {
        using var source = new AppleMusicPlaybackSource();
        var wall = DateTimeOffset.Parse("2026-12-17T01:00:00Z");
        const long start = 130_000_000_000;
        var interval = ToStopwatchTicks(TimeSpan.FromMilliseconds(1029));
        ApplySnapshot(source, TimeSpan.FromSeconds(50), wall, true, true, start, TimeSpan.Zero);
        for (var index = 1; index <= 6; index++)
        {
            ApplySnapshot(source, TimeSpan.FromSeconds(50 + index),
                wall.AddMilliseconds(index * 1029), true, false, start + index * interval,
                TimeSpan.Zero);
        }

        var tracker = GetPrivateField<PublishedPositionPhaseTracker>(source, "_phaseTracker");
        if (tracker.SampleCount == 0)
        {
            throw new InvalidOperationException("Steady publications did not reach the phase tracker.");
        }

        var pauseNow = start + 6 * interval + ToStopwatchTicks(TimeSpan.FromMilliseconds(300));
        ApplySnapshot(source, TimeSpan.FromSeconds(56), wall.AddMilliseconds(6 * 1029 + 300),
            false, true, pauseNow, TimeSpan.Zero);
        if (tracker.SampleCount != 0
            || GetPrivateField<TimeSpan>(source, "_slewRemaining") != TimeSpan.Zero)
        {
            throw new InvalidOperationException("Pause did not end the phase segment.");
        }
    }

    private sealed record RecordedPublicationSegment(
        string Name,
        int[] PublicationOffsetsMilliseconds,
        int[] RawSeconds,
        double LocalOriginMilliseconds,
        int VisualErrorMilliseconds);

    private static void InvokeApplyTrackRebaseSnapshot(
        AppleMusicPlaybackSource source,
        TimeSpan position,
        TimeSpan rawPosition,
        DateTimeOffset timelineUpdatedTime,
        bool isPlaying,
        long now,
        double? observedPositionMilliseconds,
        long capturedAt)
    {
        var method = typeof(AppleMusicPlaybackSource).GetMethod(
            "ApplyTrackRebaseSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing ApplyTrackRebaseSnapshot method.");
        method.Invoke(source,
        [
            position,
            rawPosition,
            timelineUpdatedTime,
            isPlaying,
            now,
            observedPositionMilliseconds,
            capturedAt
        ]);
    }

    private static void ApplySnapshot(
        AppleMusicPlaybackSource source,
        TimeSpan rawPosition,
        DateTimeOffset timelineUpdatedTime,
        bool isPlaying,
        bool force,
        long now,
        TimeSpan timelineAge)
    {
        var method = typeof(AppleMusicPlaybackSource).GetMethod(
            "ApplyTimelineSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing ApplyTimelineSnapshot method.");
        method.Invoke(source,
            [rawPosition, timelineUpdatedTime, isPlaying, force, now, timelineAge]);
    }

    private sealed class FakePositionObserver : IPlaybackPositionObserver
    {
        public TimeSpan Position { get; set; }
        public bool CanObserve { get; set; } = true;

        public bool TryGetPosition(out TimeSpan position)
        {
            position = Position;
            return CanObserve;
        }
    }

    private static long ToStopwatchTicks(TimeSpan elapsed) =>
        checked((long)Math.Round(elapsed.TotalSeconds * Stopwatch.Frequency));

    private static void AssertNear(
        TimeSpan actual,
        TimeSpan expected,
        TimeSpan tolerance,
        string scenario)
    {
        if ((actual - expected).Duration() > tolerance)
        {
            throw new InvalidOperationException(
                $"{scenario}: expected {expected.TotalMilliseconds:F3}ms, " +
                $"got {actual.TotalMilliseconds:F3}ms.");
        }
    }

    private static void AssertPositionError(
        TimeSpan estimate,
        TimeSpan expected,
        TimeSpan maximumError,
        string scenario)
    {
        var error = (estimate - expected).Duration();
        if (error > maximumError)
        {
            throw new InvalidOperationException(
                $"{scenario}: estimate error was {error.TotalMilliseconds:F1}ms, " +
                $"maximum {maximumError.TotalMilliseconds:F1}ms.");
        }
    }

    private static TimeSpan FloorToWholeSecond(TimeSpan value) =>
        TimeSpan.FromSeconds(Math.Floor(value.TotalSeconds));

    private static void SetPrivateField<T>(
        AppleMusicPlaybackSource source,
        string name,
        T value)
    {
        var field = typeof(AppleMusicPlaybackSource).GetField(
            name,
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing private field {name}.");
        field.SetValue(source, value);
    }

    private static T GetPrivateField<T>(AppleMusicPlaybackSource source, string name)
    {
        var field = typeof(AppleMusicPlaybackSource).GetField(
            name,
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing private field {name}.");
        return field.GetValue(source) is T value
            ? value
            : throw new InvalidOperationException($"Private field {name} had an unexpected value.");
    }

    private static TimeSpan InvokeGetAnchoredPosition(
        AppleMusicPlaybackSource source,
        long timestamp)
    {
        var method = typeof(AppleMusicPlaybackSource).GetMethod(
            "GetAnchoredPosition",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing GetAnchoredPosition method.");
        return method.Invoke(source, [timestamp]) is TimeSpan result
            ? result
            : throw new InvalidOperationException(
                "GetAnchoredPosition returned an unexpected value.");
    }
}

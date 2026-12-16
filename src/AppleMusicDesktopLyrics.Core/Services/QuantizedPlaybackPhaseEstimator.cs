namespace AppleMusicDesktopLyrics.Core.Services;

/// <summary>
/// Estimates the phase hidden by a playback position that is reported only at
/// whole-second precision. All times passed to this type must share one
/// monotonic time base.
/// </summary>
public sealed class QuantizedPlaybackPhaseEstimator
{
    private static readonly long QuantizationMarginTicks = TimeSpan.FromMilliseconds(40).Ticks;
    private static readonly long QuantizationPeriodTicks = TimeSpan.TicksPerSecond;
    private static readonly long MaximumSampleAgeTicks = TimeSpan.FromSeconds(75).Ticks;
    private static readonly long MaximumLatestSampleAgeTicks = TimeSpan.FromSeconds(3).Ticks;
    private static readonly long MaximumIntervalWidthTicks = TimeSpan.FromMilliseconds(250).Ticks;
    private static readonly long MaximumEpochShiftTicks = TimeSpan.FromMilliseconds(1500).Ticks;
    private const int MaximumSamples = 64;
    private const int MinimumSamples = 4;
    private const int MinimumTrimSamples = 8;

    private readonly List<Observation> _observations = [];
    private TimeSpan? _latestSampleTime;
    private PositionTimeInterval? _epochAnchor;
    private PositionTimeInterval? _pendingEpochReference;
    private Observation? _pendingEpochObservation;

    /// <summary>Discards all observations and any derived phase estimate.</summary>
    public void Reset()
    {
        _observations.Clear();
        _latestSampleTime = null;
        _epochAnchor = null;
        _pendingEpochReference = null;
        _pendingEpochObservation = null;
    }

    /// <summary>
    /// Adds an observation. Duplicate sample times are ignored, while valid
    /// out-of-order samples are retained if they remain inside the time window.
    /// </summary>
    public void Observe(TimeSpan rawPosition, TimeSpan sampleTime)
    {
        if (rawPosition < TimeSpan.Zero || !IsWholeSecondPosition(rawPosition))
        {
            return;
        }

        if (_observations.Any(observation => observation.SampleTime == sampleTime))
        {
            return;
        }

        var observation = new Observation(rawPosition, sampleTime);
        if (!TryCreateInterval(observation, out var interval))
        {
            return;
        }

        var latest = _latestSampleTime is { } previousLatest && previousLatest > sampleTime
            ? previousLatest
            : sampleTime;
        long oldestAllowedTicks;
        try
        {
            oldestAllowedTicks = checked(latest.Ticks - MaximumSampleAgeTicks);
        }
        catch (OverflowException)
        {
            oldestAllowedTicks = long.MinValue;
        }

        if (sampleTime.Ticks < oldestAllowedTicks)
        {
            return;
        }

        _latestSampleTime = latest;
        _observations.RemoveAll(observation =>
            observation.SampleTime.Ticks < oldestAllowedTicks);

        if (_latestSampleTime is { } oldLatest
            && sampleTime >= oldLatest
            && TryGetConfidentIntersection(sampleTime, out var oldPhase))
        {
            if (UpdatePendingEpoch(observation, interval, oldPhase))
            {
                return;
            }
        }
        else if (_pendingEpochReference is { } pendingReference
            && _pendingEpochObservation is { } pendingObservation
            && sampleTime > pendingObservation.SampleTime)
        {
            if (UpdatePendingEpoch(observation, interval, pendingReference))
            {
                return;
            }
        }

        var isNewestObservation = _latestSampleTime == sampleTime;
        AddObservation(observation);
        if (!isNewestObservation)
        {
            return;
        }

        if (TryGetConfidentIntersection(sampleTime, out var confidentPhase))
        {
            _epochAnchor = confidentPhase;
            return;
        }

        TryRebaseToLatestConfidentSuffix(sampleTime);
    }

    private bool UpdatePendingEpoch(
        Observation observation,
        PositionTimeInterval interval,
        PositionTimeInterval reference)
    {
        if (_pendingEpochReference is { } pendingReference
            && _pendingEpochObservation is { } pendingObservation
            && observation.SampleTime > pendingObservation.SampleTime)
        {
            if (!Intersects(pendingReference, interval)
                && TryCreateInterval(pendingObservation, out var pendingInterval)
                && Math.Abs((double)interval.CenterTicks - pendingReference.CenterTicks)
                    <= MaximumEpochShiftTicks
                && Intersects(pendingInterval, interval))
            {
                // Two consecutive, mutually consistent observations no longer
                // fit the previously confident epoch. Start a new collection
                // with those points instead of preserving a small seek as a
                // stale phase estimate.
                Reset();
                AddObservation(pendingObservation);
                AddObservation(observation);
                return true;
            }

            if (Intersects(pendingReference, interval))
            {
                _pendingEpochReference = null;
                _pendingEpochObservation = null;
            }
            else
            {
                _pendingEpochObservation = observation;
            }

            return false;
        }

        if (!Intersects(reference, interval))
        {
            _pendingEpochReference = reference;
            _pendingEpochObservation = observation;
        }
        else
        {
            _pendingEpochReference = null;
            _pendingEpochObservation = null;
        }

        return false;
    }

    private void AddObservation(Observation observation)
    {
        var latest = _latestSampleTime is { } previousLatest
            && previousLatest > observation.SampleTime
            ? previousLatest
            : observation.SampleTime;
        long oldestAllowedTicks;
        try
        {
            oldestAllowedTicks = checked(latest.Ticks - MaximumSampleAgeTicks);
        }
        catch (OverflowException)
        {
            oldestAllowedTicks = long.MinValue;
        }

        _latestSampleTime = latest;
        _observations.RemoveAll(existing =>
            existing.SampleTime.Ticks < oldestAllowedTicks);
        if (_epochAnchor is null && TryCreateInterval(observation, out var firstInterval))
        {
            _epochAnchor = firstInterval;
        }

        _observations.Add(observation);
        _observations.Sort(static (left, right) =>
            left.SampleTime.CompareTo(right.SampleTime));

        if (_observations.Count > MaximumSamples)
        {
            _observations.RemoveAt(0);
        }
    }

    /// <summary>
    /// Returns a playback-position estimate only when the recent observations
    /// constrain its intercept to a sufficiently narrow interval. Uncertainty
    /// is the maximum absolute error from the returned midpoint (half the
    /// surviving interval width).
    /// </summary>
    public bool TryEstimate(
        TimeSpan now,
        out QuantizedPlaybackPhaseEstimate estimate)
    {
        estimate = default;
        if (!TryGetConfidentIntersection(now, out var selected))
        {
            return false;
        }

        var midpointTicks = selected.LowerTicks + selected.WidthTicks / 2;
        long positionTicks;
        try
        {
            positionTicks = checked(now.Ticks + midpointTicks);
        }
        catch (OverflowException)
        {
            return false;
        }

        if (positionTicks < 0)
        {
            return false;
        }

        estimate = new QuantizedPlaybackPhaseEstimate(
            TimeSpan.FromTicks(positionTicks),
            TimeSpan.FromTicks((selected.WidthTicks + 1) / 2),
            GetConfidentSampleCount());
        return true;
    }

    private bool TryGetConfidentIntersection(
        TimeSpan now,
        out PositionTimeInterval intersection)
    {
        intersection = default;
        if (_observations.Count < MinimumSamples
            || _latestSampleTime is not { } latestSampleTime
            || now < latestSampleTime
            || IsOlderThan(latestSampleTime, now, MaximumLatestSampleAgeTicks))
        {
            return false;
        }

        var firstSampleTime = _observations[0].SampleTime;
        if (GetElapsedTicks(firstSampleTime, latestSampleTime) < 2 * QuantizationPeriodTicks)
        {
            return false;
        }

        if (!TryFindStableInterval(_observations, out intersection))
        {
            return false;
        }

        if (_epochAnchor is { } anchor
            && Math.Abs((double)intersection.CenterTicks - anchor.CenterTicks)
                > MaximumEpochShiftTicks)
        {
            intersection = default;
            return false;
        }

        return true;
    }

    private bool TryRebaseToLatestConfidentSuffix(TimeSpan now)
    {
        if (_latestSampleTime is not { } latestSampleTime
            || now < latestSampleTime
            || IsOlderThan(latestSampleTime, now, MaximumLatestSampleAgeTicks))
        {
            return false;
        }

        if (_epochAnchor is null
            && _observations.Count > 0
            && TryCreateInterval(_observations[0], out var initialInterval))
        {
            _epochAnchor = initialInterval;
        }

        for (var start = _observations.Count - MinimumSamples; start >= 0; start--)
        {
            var suffix = _observations.Skip(start).ToArray();
            if (!TryFindStableInterval(suffix, out var candidate))
            {
                continue;
            }

            if (start == 0)
            {
                // The complete set would have passed the normal confidence
                // check, so there is no stale prefix to discard.
                return false;
            }

            if (_epochAnchor is { } anchor
                && Math.Abs((double)candidate.CenterTicks - anchor.CenterTicks)
                    > MaximumEpochShiftTicks)
            {
                continue;
            }

            _observations.RemoveRange(0, start);
            _epochAnchor = candidate;
            return true;
        }

        return false;
    }

    private static bool TryFindStableInterval(
        IReadOnlyList<Observation> observations,
        out PositionTimeInterval intersection)
    {
        intersection = default;
        if (observations.Count < MinimumSamples
            || GetElapsedTicks(observations[0].SampleTime, observations[^1].SampleTime)
                < 2 * QuantizationPeriodTicks)
        {
            return false;
        }

        var intervals = new List<PositionTimeInterval>(observations.Count);
        foreach (var observation in observations)
        {
            if (!TryCreateInterval(observation, out var interval))
            {
                return false;
            }

            intervals.Add(interval);
        }

        var candidate = Intersect(intervals, excludedIndex: -1);
        if (candidate is null || candidate.Value.WidthTicks > MaximumIntervalWidthTicks)
        {
            if (intervals.Count < MinimumTrimSamples)
            {
                return false;
            }

            // Permit exactly one anomalous point. Each candidate omits one
            // complete sample so one bad reading cannot provide both trimmed
            // endpoints from separate observations.
            PositionTimeInterval? robustIntersection = null;
            for (var index = 0; index < intervals.Count; index++)
            {
                var trimmed = Intersect(intervals, index);
                if (trimmed is null)
                {
                    continue;
                }

                robustIntersection = robustIntersection is null
                    ? trimmed
                    : Combine(robustIntersection.Value, trimmed.Value);
                if (robustIntersection is null)
                {
                    return false;
                }
            }

            candidate = robustIntersection;
        }

        if (candidate is null || candidate.Value.WidthTicks > MaximumIntervalWidthTicks)
        {
            return false;
        }

        intersection = candidate.Value;
        return true;
    }

    private int GetConfidentSampleCount()
    {
        var intervals = new List<PositionTimeInterval>(_observations.Count);
        foreach (var observation in _observations)
        {
            if (!TryCreateInterval(observation, out var interval))
            {
                return _observations.Count;
            }

            intervals.Add(interval);
        }

        var completeIntersection = Intersect(intervals, excludedIndex: -1);
        return completeIntersection is null
                || completeIntersection.Value.WidthTicks > MaximumIntervalWidthTicks
            ? _observations.Count - 1
            : _observations.Count;
    }

    private static bool IsWholeSecondPosition(TimeSpan position)
    {
        var remainder = position.Ticks % QuantizationPeriodTicks;
        return Math.Min(remainder, QuantizationPeriodTicks - remainder)
            <= TimeSpan.FromMilliseconds(1).Ticks;
    }

    private static bool IsOlderThan(TimeSpan sampleTime, TimeSpan now, long ageTicks)
    {
        try
        {
            return checked(now.Ticks - sampleTime.Ticks) > ageTicks;
        }
        catch (OverflowException)
        {
            return now > sampleTime;
        }
    }

    private static long GetElapsedTicks(TimeSpan start, TimeSpan end)
    {
        try
        {
            return checked(end.Ticks - start.Ticks);
        }
        catch (OverflowException)
        {
            return long.MaxValue;
        }
    }

    private static bool TryCreateInterval(
        Observation observation,
        out PositionTimeInterval interval)
    {
        try
        {
            var lower = checked(
                observation.RawPosition.Ticks
                - QuantizationMarginTicks
                - observation.SampleTime.Ticks);
            var upper = checked(
                observation.RawPosition.Ticks
                + QuantizationPeriodTicks
                + QuantizationMarginTicks
                - observation.SampleTime.Ticks);
            interval = new PositionTimeInterval(lower, upper);
            return true;
        }
        catch (OverflowException)
        {
            interval = default;
            return false;
        }
    }

    private static PositionTimeInterval? Intersect(
        IReadOnlyList<PositionTimeInterval> intervals,
        int excludedIndex)
    {
        var lower = long.MinValue;
        var upper = long.MaxValue;
        for (var index = 0; index < intervals.Count; index++)
        {
            if (index == excludedIndex)
            {
                continue;
            }

            lower = Math.Max(lower, intervals[index].LowerTicks);
            upper = Math.Min(upper, intervals[index].UpperTicks);
            if (lower > upper)
            {
                return null;
            }
        }

        return new PositionTimeInterval(lower, upper);
    }

    private static PositionTimeInterval? Combine(
        PositionTimeInterval left,
        PositionTimeInterval right)
    {
        var lower = Math.Max(left.LowerTicks, right.LowerTicks);
        var upper = Math.Min(left.UpperTicks, right.UpperTicks);
        return lower <= upper
            ? new PositionTimeInterval(lower, upper)
            : null;
    }

    private static bool Intersects(
        PositionTimeInterval left,
        PositionTimeInterval right) =>
        Math.Max(left.LowerTicks, right.LowerTicks)
        <= Math.Min(left.UpperTicks, right.UpperTicks);

    private readonly record struct Observation(TimeSpan RawPosition, TimeSpan SampleTime);

    private readonly record struct PositionTimeInterval(long LowerTicks, long UpperTicks)
    {
        public long WidthTicks => UpperTicks - LowerTicks;
        public long CenterTicks => LowerTicks + WidthTicks / 2;
    }
}

public readonly record struct QuantizedPlaybackPhaseEstimate(
    TimeSpan Position,
    TimeSpan Uncertainty,
    int SampleCount);
